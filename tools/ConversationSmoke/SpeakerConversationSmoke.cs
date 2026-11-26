using Blitztext.Core.Conversation;
using Blitztext.Core.Transcription;
using Blitztext.Windows.Platform;

internal static class SpeakerConversationSmoke
{
    // English fixtures: A/B/A (automatic) or A/B/C/A/B (known count).
    internal static async Task RunAsync(string model, string syntheticAudio, bool threeSpeakers)
    {
        var folder = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"blitztext-speaker-smoke-{Guid.NewGuid():N}")).FullName;
        try
        {
            var computer = Path.Combine(folder, "computer.wav");
            ConversationAudio.Normalize(syntheticAudio, computer);
            using var whisper = new LocalWhisperTranscriber(model, requireCuda: true);
            var tracks = ConversationAudio.SplitOnPauses(computer, "Andere Teilnehmer");
            var entries = await new ConversationProcessor(whisper).ProcessAsync(tracks, "en", null, default);
            var words = entries.Sum(s => s.Words?.Count ?? 0);
            if (words < 6) throw new InvalidDataException("Whisper lieferte zu wenige Wortzeitstempel.");
            var file = new ConversationTranscriptFile(Path.Combine(folder, "smoke.md"), "# Synthetic");
            await file.SaveAsync(entries, "Beendet");
            SpeakerJobs.Prepare(folder, file, threeSpeakers ? 3 : null);
            var job = await SpeakerJobs.RunAsync(folder);
            var labels = job.Turns!.Select(t => t.Source).Where(t => t.StartsWith("Sprecher ", StringComparison.Ordinal)
                && int.TryParse(t.AsSpan("Sprecher ".Length), out _)).ToList();
            var changes = labels.Where((s, i) => i == 0 || s != labels[i - 1]);
            string[] expected = threeSpeakers ? ["Sprecher 1", "Sprecher 2", "Sprecher 3", "Sprecher 1", "Sprecher 2"]
                : ["Sprecher 1", "Sprecher 2", "Sprecher 1"];
            if (!changes.SequenceEqual(expected))
                throw new InvalidDataException("Die Sprecherfolge im Markdown stimmt nicht: " + string.Join(", ", changes));
            var original = string.Join(" ", entries.Select(e => e.Text));
            if (string.Join(" ", job.Turns!.Select(e => e.Text)) != original)
                throw new InvalidDataException("Der Wortlaut hat sich bei der Zuordnung geändert.");
            if (!job.Complete || !File.ReadAllText(file.Path).Contains("Sprecher 2:") || File.Exists(computer))
                throw new InvalidDataException("Das Speichern des fertigen Sprechertranskripts ist fehlgeschlagen.");
            Console.WriteLine($"PASS: {LocalWhisperTranscriber.Backend}, {words} Wörter mit Zeitstempel, {string.Join(", ", expected)} im gespeicherten Markdown.");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
