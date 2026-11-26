using System.Text;
using Blitztext.Core.Transcription;
namespace Blitztext.Core.Conversation;
public sealed record ConversationEntry(string Source, TimeSpan Start, TimeSpan End, string Text)
{
    public IReadOnlyList<TimedWord>? Words { get; init; }
}
public sealed record ConversationTrack(string Source, string AudioPath, bool HasSignal, TimeSpan Offset = default, TimeSpan Duration = default);
public sealed class ConversationProcessor(ISegmentTranscriber transcriber)
{
    public async Task<IReadOnlyList<ConversationEntry>> ProcessAsync(
        IReadOnlyList<ConversationTrack> tracks, string language,
        IProgress<string>? progress, CancellationToken token)
    {
        var entries = new List<ConversationEntry>();
        foreach (var track in tracks)
        {
            token.ThrowIfCancellationRequested();
            if (!track.HasSignal) continue;
            progress?.Report(track.Source + " wird lokal transkribiert ...");
            var segments = track.Source == "Andere Teilnehmer"
                ? await transcriber.TranscribeTimedSegmentsAsync(track.AudioPath, language, token)
                : await transcriber.TranscribeSegmentsAsync(track.AudioPath, language, token);
            foreach (var segment in segments)
            {
                var text = TranscriptionQualityService.CleanedTranscript(segment.Text);
                if (string.IsNullOrWhiteSpace(text) ||
                    TranscriptionQualityService.IsLikelyArtifact(text, segment.End - segment.Start)) continue;
                entries.Add(new(track.Source, segment.Start + track.Offset, segment.End + track.Offset, text)
                {
                    Words = track.Source == "Andere Teilnehmer" ? segment.Words?.Select(word => word with
                    {
                        Start = word.Start + track.Offset,
                        End = word.End + track.Offset
                    }).ToArray() : null
                });
            }
        }
        return entries.OrderBy(s => s.Start).ThenBy(s => s.Source, StringComparer.Ordinal).ToArray();
    }
}
public static class ConversationFormatter
{
    public static string Format(IEnumerable<ConversationEntry> entries)
    {
        var text = new StringBuilder();
        foreach (var turn in GroupTurns(entries)) AppendTurn(text, turn);
        return text.ToString();
    }
    public static IReadOnlyList<ConversationEntry> GroupTurns(IEnumerable<ConversationEntry> entries)
    {
        var turns = new List<ConversationEntry>();
        ConversationEntry? turn = null;
        var words = new StringBuilder();
        foreach (var entry in entries.OrderBy(e => e.Start).ThenBy(e => e.Source, StringComparer.Ordinal))
        {
            if (turn is not null && string.Equals(turn.Source, entry.Source, StringComparison.Ordinal))
            {
                if (entry.End > turn.End) turn = turn with { End = entry.End };
                words.Append(' ').Append(entry.Text);
            }
            else
            {
                if (turn is not null) turns.Add(turn with { Text = words.ToString(), Words = null });
                turn = entry;
                words.Clear().Append(entry.Text);
            }
        }
        if (turn is not null) turns.Add(turn with { Text = words.ToString(), Words = null });
        return turns;
    }
    private static void AppendTurn(StringBuilder text, ConversationEntry turn)
        => text.AppendLine($"[{Stamp(turn.Start)} - {Stamp(turn.End)}] {turn.Source}: {turn.Text}");
    private static string Stamp(TimeSpan time)
        => $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
}
