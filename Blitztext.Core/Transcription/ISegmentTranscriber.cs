namespace Blitztext.Core.Transcription;
public sealed record TimedWord(TimeSpan Start, TimeSpan End, string Text);
public sealed record TranscriptionSegment(TimeSpan Start, TimeSpan End, string Text)
{
    public IReadOnlyList<TimedWord>? Words { get; init; }
}
public interface ISegmentTranscriber
{
    Task<IReadOnlyList<TranscriptionSegment>> TranscribeSegmentsAsync(
        string audioPath, string language, CancellationToken cancellationToken);
    Task<IReadOnlyList<TranscriptionSegment>> TranscribeTimedSegmentsAsync(
        string audioPath, string language, CancellationToken cancellationToken)
        => TranscribeSegmentsAsync(audioPath, language, cancellationToken);
}
