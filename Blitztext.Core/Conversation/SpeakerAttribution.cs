using Blitztext.Core.Transcription;

namespace Blitztext.Core.Conversation;

public sealed record SpeakerInterval(int Speaker, double Start, double End);

public static class SpeakerAttribution
{
    public static IReadOnlyList<ConversationEntry> Align(IReadOnlyList<ConversationEntry> entries,
        IReadOnlyList<SpeakerInterval> intervals)
    {
        var timeline = new Timeline(intervals);
        var result = new List<ConversationEntry>();
        foreach (var entry in entries)
        {
            if (entry.Source != "Andere Teilnehmer")
            {
                result.Add(entry);
                continue;
            }
            if (entry.Words is { Count: > 0 } words && UsableWords(entry, words))
            {
                foreach (var word in words)
                    result.Add(new(timeline.Label(word.Start, word.End, true), word.Start, word.End, word.Text));
            }
            else result.Add(entry with { Source = timeline.Label(entry.Start, entry.End, false), Words = null });
        }
        return ConversationFormatter.GroupTurns(result);
    }

    private static bool UsableWords(ConversationEntry entry, IReadOnlyList<TimedWord> words)
    {
        if (!string.Equals(entry.Text, string.Join(" ", words.Select(w => w.Text)), StringComparison.Ordinal))
            return false;
        var previous = entry.Start;
        foreach (var word in words)
        {
            if (word.Start < previous || word.End < word.Start || word.End > entry.End) return false;
            previous = word.Start;
        }
        return true;
    }

    // Sweep interval endpoints once. Repeated intervals from the same speaker are counted once.
    private sealed class Timeline
    {
        private readonly double[] boundaries;
        private readonly int[] speakers;
        public Timeline(IReadOnlyList<SpeakerInterval> intervals)
        {
            if (intervals.Any(t => t.Speaker < 1 || !double.IsFinite(t.Start) || !double.IsFinite(t.End)
                || t.Start < 0 || t.Start >= t.End))
                throw new InvalidDataException("Ungültiges Zeitfenster in der Sprechererkennung.");
            var events = intervals.SelectMany(t => new[]
                { (Time: t.Start, t.Speaker, Delta: 1), (Time: t.End, t.Speaker, Delta: -1) })
                .GroupBy(e => e.Time).OrderBy(g => g.Key).ToArray();
            boundaries = new double[events.Length];
            speakers = new int[events.Length];
            var active = new Dictionary<int, int>();
            for (var i = 0; i < events.Length; i++)
            {
                foreach (var e in events[i])
                {
                    int count = active.GetValueOrDefault(e.Speaker) + e.Delta;
                    if (count == 0) active.Remove(e.Speaker);
                    else active[e.Speaker] = count;
                }
                boundaries[i] = events[i].Key;
                speakers[i] = active.Count switch { 0 => 0, 1 => active.Keys.First(), _ => -1 };
            }
        }

        public string Label(TimeSpan start, TimeSpan end, bool isWord)
        {
            var from = start.TotalSeconds;
            var until = Math.Max(end.TotalSeconds, from + 0.01);
            var length = until - from;
            var scores = new Dictionary<int, double>();
            var index = Array.BinarySearch(boundaries, from);
            if (index < 0) index = Math.Max(0, ~index - 1);
            for (; index + 1 < boundaries.Length && boundaries[index] < until; index++)
            {
                var id = speakers[index];
                if (id == 0) continue;
                var duration = Math.Min(until, boundaries[index + 1]) - Math.Max(from, boundaries[index]);
                if (duration > 0) scores[id] = scores.GetValueOrDefault(id) + duration;
            }

            if (scores.Remove(-1, out var simultaneous) && simultaneous >= Math.Min(0.18, length * 0.30))
                return "Überlappung";
            var best = scores.OrderByDescending(score => score.Value).Take(2).ToArray();
            if (best.Length == 0 || best[0].Value < length * 0.25) return "Nicht zugeordnet";
            // If word timestamps are unavailable, keep a multi-speaker sentence intact for review.
            if (best.Length == 2 && (best[1].Value >= best[0].Value * 0.65 || (!isWord && best[1].Value >= 0.20)))
                return "Sprecher unklar";
            return $"Sprecher {best[0].Key}";
        }
    }
}
