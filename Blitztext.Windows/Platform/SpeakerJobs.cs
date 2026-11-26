using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Blitztext.Core.Conversation;

namespace Blitztext.Windows.Platform;

public sealed record SpeakerJob(string Directory, string TranscriptPath, string Header, ConversationEntry[] Baseline,
    string PublishedHash, ConversationEntry[]? Turns = null, bool NeedsPublish = false,
    string? RenameTarget = null, int Revision = 0, int? ExpectedSpeakerCount = null)
{
    public string DisplayName => Path.GetFileName(TranscriptPath);
    public bool Complete => Turns is not null && !NeedsPublish;
}

public sealed record SpeakerJobInfo(string Directory, string? TranscriptPath, bool NeedsWork)
{
    public string DisplayName => TranscriptPath is null ? "Gespräch wiederherstellen" : Path.GetFileName(TranscriptPath);
}

public static class SpeakerJobs
{
    public static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "BlitztextLocal", "speaker-jobs");
    private static readonly SemaphoreSlim Gate = new(1);
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };
    private sealed record EngineResult(int Version, SpeakerInterval[]? Turns);

    private static string State(string folder) => Path.Combine(folder, "job.json");
    private static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    private static string FileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static void Atomic(string path, byte[] bytes)
    {
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(temporary, path, true);
        }
        finally { File.Delete(temporary); }
    }
    private static string Index(string directory) => Path.Combine(directory, "summary.json");
    private static void IndexJob(SpeakerJob job) =>
        Atomic(Index(job.Directory), JsonSerializer.SerializeToUtf8Bytes(new SpeakerJobInfo(job.Directory,
            job.TranscriptPath, !job.Complete || job.RenameTarget is not null), Json));

    private static SpeakerJob Save(SpeakerJob job)
    {
        // A missing summary is treated as pending after an interrupted commit.
        File.Delete(Index(job.Directory));
        Atomic(State(job.Directory), JsonSerializer.SerializeToUtf8Bytes(job, Json));
        IndexJob(job);
        return job;
    }
    public static SpeakerJob Prepare(string directory, ConversationTranscriptFile transcript, int? expectedSpeakerCount = null)
    {
        if (expectedSpeakerCount is < 1 or > 32) throw new ArgumentOutOfRangeException(nameof(expectedSpeakerCount));
        if (File.Exists(State(directory))) throw new IOException("Dieses Gespräch ist bereits vorgemerkt.");
        var baseline = File.ReadAllBytes(transcript.Path);
        Atomic(Path.Combine(directory, "baseline.md"), baseline);
        return Save(new(directory, transcript.Path, transcript.Header, transcript.Entries.ToArray(), Hash(baseline),
            ExpectedSpeakerCount: expectedSpeakerCount));
    }
    private static SpeakerJob Read(string directory) =>
        (JsonSerializer.Deserialize<SpeakerJob>(File.ReadAllBytes(State(directory)), Json)
            ?? throw new InvalidDataException("Gesprächsauftrag ist unlesbar.")) with { Directory = directory };

    public static IReadOnlyList<SpeakerJobInfo> List(string? root = null)
    {
        root ??= Root;
        if (!Directory.Exists(root)) return [];
        var jobs = new List<SpeakerJobInfo>();
        foreach (var folder in Directory.EnumerateDirectories(root))
        {
            if (!File.Exists(State(folder))) continue;
            SpeakerJobInfo? info = null;
            try
            {
                if (File.Exists(Index(folder)))
                    info = JsonSerializer.Deserialize<SpeakerJobInfo>(File.ReadAllBytes(Index(folder)), Json);
            }
            catch (Exception error) when (error is IOException or JsonException)
            {
                AppLog.Write("Gesprächsübersicht wird wiederhergestellt: " + error.Message);
            }
            jobs.Add(info is null ? new(folder, null, true) : info with { Directory = folder });
        }
        return jobs.OrderByDescending(j => File.GetCreationTimeUtc(j.Directory)).ToArray();
    }
    public static async Task ResumeAsync(string? root = null)
    {
        foreach (var job in List(root))
        {
            if (!job.NeedsWork && !File.Exists(Path.Combine(job.Directory, "computer.wav")) &&
                !File.Exists(Path.Combine(job.Directory, "microphone.wav"))) continue;
            try { await RunAsync(job.Directory); }
            catch (Exception error) { AppLog.Write("Sprecheranalyse erneut über das Gesprächsfenster starten: " + error.Message); }
        }
    }
    public static SpeakerJob Snapshot(string directory) => Read(directory);

    public static async Task<SpeakerJob> RunAsync(string directory,
        Func<SpeakerJob, Task<IReadOnlyList<SpeakerInterval>>>? detect = null)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var job = ResolveRename(Read(directory));
            if (job.Complete)
            {
                IndexJob(job);
                CleanupAudio(job.Directory);
                return job;
            }
            if (job.Turns is null)
            {
                IReadOnlyList<SpeakerInterval> intervals = job.Baseline.Any(e => e.Source == "Andere Teilnehmer")
                    ? await (detect ?? DetectAsync)(job).ConfigureAwait(false) : [];
                if (job.ExpectedSpeakerCount is { } count && intervals.Any(t => t.Speaker > count))
                    throw new InvalidDataException("Die Sprechererkennung hat die vorgegebene Sprecherzahl überschritten.");
                var aligned = SpeakerAttribution.Align(job.Baseline, intervals);
                job = Save(job with { Turns = aligned.ToArray(), NeedsPublish = true });
            }
            return Publish(job);
        }
        finally { Gate.Release(); }
    }
    private static async Task<IReadOnlyList<SpeakerInterval>> DetectAsync(SpeakerJob job)
    {
        var directory = job.Directory;
        var runner = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "BlitztextLocalReserve", "SpeakerDiarization", "v2", "SpeakerDiarization.exe");
        var installer = Path.Combine(AppContext.BaseDirectory, "scripts", "Install-SpeakerDiarization.ps1");
        var powershell = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PowerShell", "7", "pwsh.exe");
        var shell = File.Exists(powershell) ? powershell : "pwsh.exe";
        await RunToolAsync(shell, ["-NoLogo", "-NoProfile", "-NonInteractive", "-File", installer, "-Offline"],
            AppContext.BaseDirectory, "Lokales Sprecherpaket prüfen").ConfigureAwait(false);
        var normalized = Path.Combine(directory, "analysis-" + Guid.NewGuid().ToString("N") + ".wav");
        var output = Path.ChangeExtension(normalized, ".json");
        try
        {
            ConversationAudio.Normalize(Path.Combine(directory, "computer.wav"), normalized);
            string[] arguments = job.ExpectedSpeakerCount is { } count
                ? [normalized, output, count.ToString(System.Globalization.CultureInfo.InvariantCulture)] : [normalized, output];
            await RunToolAsync(runner, arguments, Path.GetDirectoryName(runner)!, "Sprechererkennung").ConfigureAwait(false);
            var result = JsonSerializer.Deserialize<EngineResult>(File.ReadAllBytes(output), Json);
            if (result?.Version != 1 || result.Turns is null || result.Turns.Any(t =>
                    t.Speaker < 1 || !double.IsFinite(t.Start) || !double.IsFinite(t.End) || t.Start < 0 || t.End <= t.Start))
                throw new InvalidDataException("Ungültige Zeiten oder Sprecher im Ergebnis der Sprechererkennung.");
            return result.Turns;
        }
        finally { File.Delete(normalized); File.Delete(output); }
    }
    private static async Task RunToolAsync(string path, string[] arguments, string workingDirectory, string action)
    {
        var start = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true, WorkingDirectory = workingDirectory };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException(action + " konnte nicht starten.");
        var errors = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEndAsync();
        await Task.WhenAll(process.WaitForExitAsync(), output, errors).ConfigureAwait(false);
        if (process.ExitCode == 0) return;
        var detail = (await errors).Trim();
        throw new IOException($"{action} fehlgeschlagen ({process.ExitCode}). {detail[..Math.Min(detail.Length, 600)]}");
    }
    private static SpeakerJob Publish(SpeakerJob job)
    {
        var header = job.Header.Replace("Andere Teilnehmer: Computerton", "Computerton")
            .Replace("Keine individuelle Sprechererkennung.", job.Baseline.Any(e => e.Source == "Andere Teilnehmer")
                ? "Automatische Sprecherzuordnung für den Computerton." : "Kein transkribierter Beitrag im Computerton.");
        if (job.ExpectedSpeakerCount is { } count) header += $"\nVorgegebene Sprecherzahl im Computerton: {count}\n";
        var document = Encoding.UTF8.GetBytes(header + "\nStatus: Beendet\n\n" + ConversationFormatter.Format(job.Turns!));
        var expected = Hash(document);
        var actual = FileHash(job.TranscriptPath);
        if (actual != expected)
        {
            if (actual != job.PublishedHash)
                throw new IOException("Die Markdown-Datei wurde extern geändert. Änderungen sichern und die letzte Blitztext-Fassung wiederherstellen.");
            Atomic(job.TranscriptPath, document);
        }
        var published = Save(job with { PublishedHash = expected, NeedsPublish = false, Revision = job.Revision + 1 });
        CleanupAudio(job.Directory);
        return published;
    }
    private static void CleanupAudio(string directory)
    {
        foreach (var name in new[] { "microphone.wav", "computer.wav" })
        {
            try { File.Delete(Path.Combine(directory, name)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { AppLog.Write("Audio konnte nach Abschluss nicht entfernt werden: " + ex.Message); }
        }
    }
    public static async Task<SpeakerJob> EditAsync(SpeakerJob selected, int turnIndex, string label, bool all)
    {
        label = label.Trim();
        if (label.Length is 0 or > 80 || label.Contains(':') || label.Any(char.IsControl) ||
            label.Equals("Du", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Bitte einen Teilnehmernamen mit 1 bis 80 Zeichen ohne Doppelpunkt eingeben. Du ist dem Mikrofon vorbehalten.");
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var job = ResolveRename(Read(selected.Directory));
            if (!job.Complete || job.Revision != selected.Revision)
                throw new IOException("Das Gespräch hat sich geändert. Bitte neu öffnen.");
            var entries = job.Turns!.ToArray();
            var source = entries[turnIndex].Source;
            if (source == "Du") throw new ArgumentException("Die Mikrofonspur ist fest Du zugeordnet.");
            if (all && (source is "Nicht zugeordnet" or "Überlappung" or "Sprecher unklar" or "Andere Teilnehmer"))
                throw new ArgumentException("Bei unklarer Zuordnung bitte einen einzelnen Beitrag korrigieren.");
            for (var i = 0; i < entries.Length; i++)
                if (i == turnIndex || all && entries[i].Source == source) entries[i] = entries[i] with { Source = label };
            if (FileHash(job.TranscriptPath) != job.PublishedHash) throw new IOException("Die Markdown-Datei wurde extern geändert.");
            return Publish(Save(job with { Turns = ConversationFormatter.GroupTurns(entries).ToArray(), NeedsPublish = true }));
        }
        finally { Gate.Release(); }
    }
    private static SpeakerJob ResolveRename(SpeakerJob job)
    {
        if (job.RenameTarget is not { } target) return job;
        if (File.Exists(job.TranscriptPath)) return Save(job with { RenameTarget = null });
        if (!File.Exists(target) || FileHash(target) != job.PublishedHash)
            throw new IOException("Die umbenannte Transkriptdatei konnte nicht sicher zugeordnet werden.");
        return Save(job with { TranscriptPath = target, RenameTarget = null });
    }
    public static async Task<SpeakerJob> RenameAsync(SpeakerJob selected, string title)
    {
        await Gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var job = ResolveRename(Read(selected.Directory));
            var file = new ConversationTranscriptFile(job.TranscriptPath, job.Header);
            if (FileHash(file.Path) != job.PublishedHash) throw new IOException("Die Markdown-Datei wurde extern geändert.");
            file.Rename(title, target => Save(job with { RenameTarget = target }));
            return Save(job with { TranscriptPath = file.Path, RenameTarget = null });
        }
        finally { Gate.Release(); }
    }
}
