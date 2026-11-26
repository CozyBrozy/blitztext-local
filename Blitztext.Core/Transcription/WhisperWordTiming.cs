using System.Text.RegularExpressions;
using Whisper.net;

namespace Blitztext.Core.Transcription;

internal static class WhisperWordTiming
{
    public static IReadOnlyList<TimedWord>? Read(SegmentData segment)
    {
        // Whisper's base vocabulary ends at 50256. Later IDs are control or timestamp tokens.
        var tokens = segment.Tokens.Where(t => t.Id <= 50256 && !string.IsNullOrEmpty(t.Text))
            .Select(t => (Text: t.Text!, t.Start, t.End)).ToArray();
        var text = string.Concat(tokens.Select(t => t.Text));
        // Split UTF-8 code points can be returned as replacement characters in individual tokens.
        // The segment text is authoritative. If alignment fails, retain it intact.
        if (!string.Equals(text.Trim(), segment.Text.Trim(), StringComparison.Ordinal)) return null;
        var words = new List<TimedWord>();
        var tokenIndex = 0;
        var charOffset = 0;
        foreach (Match match in Regex.Matches(text, @"\S+"))
        {
            while (tokenIndex < tokens.Length && charOffset + tokens[tokenIndex].Text.Length <= match.Index)
                charOffset += tokens[tokenIndex++].Text.Length;
            long first = long.MaxValue, last = -1;
            var position = charOffset;
            for (int i = tokenIndex; i < tokens.Length && position < match.Index + match.Length; i++)
            {
                var token = tokens[i];
                position += token.Text.Length;
                if (token.Start < 0 || token.End < token.Start) continue;
                first = Math.Min(first, token.Start);
                last = Math.Max(last, token.End);
            }
            if (last < 0) return null;
            var start = TimeSpan.FromMilliseconds(first * 10);
            var end = TimeSpan.FromMilliseconds(last * 10);
            if (start < segment.Start) start = segment.Start;
            if (end > segment.End) end = segment.End;
            if (end < start || (words.Count > 0 && start < words[^1].Start)) return null;
            words.Add(new(start, end, match.Value));
        }
        return words.Count > 0 && words.Any(w => w.End > w.Start) ? words : null;
    }
}
