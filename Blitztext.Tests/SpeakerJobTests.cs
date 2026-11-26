using Blitztext.Core.Conversation;
using Blitztext.Windows.Platform;

namespace Blitztext.Tests;

public sealed class SpeakerJobTests : IDisposable
{
    private readonly string directory = Directory.CreateTempSubdirectory("blitztext-speaker-test-").FullName;

    private async Task<SpeakerJob> Prepare(int? expectedSpeakerCount = null)
    {
        var transcript = new ConversationTranscriptFile(Path.Combine(directory, "meeting.md"), "# Gespräch");
        await transcript.SaveAsync([
            new("Andere Teilnehmer", TimeSpan.Zero, TimeSpan.FromSeconds(2), "Hallo."),
            new("Du", TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), "Danke."),
            new("Andere Teilnehmer", TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(4), "Bis bald.")
        ], "Beendet");
        File.WriteAllBytes(Path.Combine(directory, "microphone.wav"), [1]);
        File.WriteAllBytes(Path.Combine(directory, "computer.wav"), [2]);
        return SpeakerJobs.Prepare(directory, transcript, expectedSpeakerCount);
    }
    private static Task<IReadOnlyList<SpeakerInterval>> Detect(SpeakerJob _) =>
        Task.FromResult<IReadOnlyList<SpeakerInterval>>([new(1, 0, 2), new(1, 3, 4)]);

    [Fact]
    public async Task FailedInferenceRetainsBothTracksAndBaselineThenRetriesOnce()
    {
        var job = await Prepare();
        var baseline = File.ReadAllBytes(job.TranscriptPath);
        await Assert.ThrowsAsync<IOException>(() => SpeakerJobs.RunAsync(directory, _ => throw new IOException()));
        Assert.Equal(baseline, File.ReadAllBytes(job.TranscriptPath));
        Assert.Equal(baseline, File.ReadAllBytes(Path.Combine(directory, "baseline.md")));
        Assert.True(File.Exists(Path.Combine(directory, "computer.wav")));
        Assert.True(File.Exists(Path.Combine(directory, "microphone.wav")));
        var calls = 0;
        async Task<IReadOnlyList<SpeakerInterval>> Count(SpeakerJob savedJob)
        {
            calls++;
            await Task.Yield();
            return await Detect(savedJob);
        }
        var jobs = await Task.WhenAll(SpeakerJobs.RunAsync(directory, Count), SpeakerJobs.RunAsync(directory, Count));
        Assert.Equal(1, calls);
        Assert.All(jobs, j => Assert.True(j.Complete));
        Assert.Contains("Sprecher 1: Hallo.", File.ReadAllText(job.TranscriptPath));
        Assert.False(File.Exists(Path.Combine(directory, "computer.wav")));
        Assert.False(File.Exists(Path.Combine(directory, "microphone.wav")));
    }
    [Fact]
    public async Task PublicationResumesFromCheckpointAndProtectsExternalChanges()
    {
        var job = await Prepare();
        File.WriteAllText(job.TranscriptPath, "Externe Bearbeitung");
        await Assert.ThrowsAsync<IOException>(() => SpeakerJobs.RunAsync(directory, Detect));
        Assert.Equal("Externe Bearbeitung", File.ReadAllText(job.TranscriptPath));
        Assert.True(File.Exists(Path.Combine(directory, "computer.wav")));
        File.Copy(Path.Combine(directory, "baseline.md"), job.TranscriptPath, true);
        var recovered = await SpeakerJobs.RunAsync(directory, _ => throw new Exception("Unexpected inference"));
        Assert.True(recovered.Complete);
        var named = await SpeakerJobs.EditAsync(recovered, 0, "Kim", all: true);
        Assert.Equal(new[] { "Kim", "Du", "Kim" }, named.Turns!.Select(e => e.Source));
        var changed = await SpeakerJobs.EditAsync(named, 2, "Ada", all: false);
        Assert.Equal(new[] { "Kim", "Du", "Ada" }, changed.Turns!.Select(e => e.Source));
        await Assert.ThrowsAsync<IOException>(() => SpeakerJobs.EditAsync(named, 0, "Veraltet", false));
        var renamed = await SpeakerJobs.RenameAsync(changed, "Notizen");
        Assert.Equal("Notizen.md", renamed.DisplayName);
        Assert.False(File.Exists(job.TranscriptPath));
        var reopened = await SpeakerJobs.RunAsync(directory, _ => throw new Exception("Unexpected inference"));
        Assert.Equal(renamed.TranscriptPath, reopened.TranscriptPath);
        Assert.Contains("Ada: Bis bald.", File.ReadAllText(reopened.TranscriptPath));
    }
    [Fact]
    public async Task SilentComputerBypassesRunnerAndStartupRepairsInterruptedCleanup()
    {
        var folder = Directory.CreateDirectory(Path.Combine(directory, "capture")).FullName;
        var transcript = new ConversationTranscriptFile(Path.Combine(directory, "silent.md"), "# Gespräch");
        await transcript.SaveAsync([new("Du", TimeSpan.Zero, TimeSpan.FromSeconds(1), "Mein Beitrag.")], "Beendet");
        SpeakerJobs.Prepare(folder, transcript);
        var raw = Path.Combine(folder, "computer.wav");
        File.WriteAllBytes(raw, []);
        using (File.Open(raw, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var done = await SpeakerJobs.RunAsync(folder, _ => throw new Exception("Unexpected inference"));
            Assert.True(done.Complete);
            Assert.Contains("Du: Mein Beitrag.", File.ReadAllText(transcript.Path));
            Assert.True(File.Exists(raw));
        }
        File.Delete(Path.Combine(folder, "summary.json"));
        Assert.True(Assert.Single(SpeakerJobs.List(directory)).NeedsWork);
        await SpeakerJobs.ResumeAsync(directory);
        Assert.False(File.Exists(raw));
        Assert.False(Assert.Single(SpeakerJobs.List(directory)).NeedsWork);
        // A history refresh uses only the compact summary, including after restart.
        using (File.Open(Path.Combine(folder, "job.json"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.Equal("silent.md", Assert.Single(SpeakerJobs.List(directory)).DisplayName);
            await SpeakerJobs.ResumeAsync(directory);
        }
    }

    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public async Task KnownCountSurvivesRetryAndOnlyAppliesToComputer()
    {
        var job = await Prepare(3);
        await Assert.ThrowsAsync<InvalidDataException>(() => SpeakerJobs.RunAsync(directory, persisted =>
        {
            Assert.Equal(3, persisted.ExpectedSpeakerCount);
            return Task.FromResult<IReadOnlyList<SpeakerInterval>>([new(4, 0, 4)]);
        }));
        Assert.True(File.Exists(Path.Combine(directory, "computer.wav")));
        var result = await SpeakerJobs.RunAsync(directory, Detect);
        Assert.Equal(3, result.ExpectedSpeakerCount);
        Assert.Contains("Vorgegebene Sprecherzahl im Computerton: 3", File.ReadAllText(job.TranscriptPath));
        Assert.Contains(result.Turns!, turn => turn.Source == "Du");
    }
}
