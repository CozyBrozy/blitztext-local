using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Blitztext.Core.Transcription;

namespace Blitztext.Core.Settings;

public sealed class LocalStartupRecovery(
    string reserveDirectory,
    IReadOnlyDictionary<string, (long Length, string Sha256)>? verifiedModels = null)
{
    private const string FullModelName = "ggml-large-v3.bin";

    private static readonly IReadOnlyDictionary<string, (long Length, string Sha256)> DefaultModels =
        new Dictionary<string, (long Length, string Sha256)>(StringComparer.Ordinal)
        {
            ["ggml-base.bin"] = (147951465, "60ED5BC3DD14EEA856493D334349B405782DDCAF0028D4B5DF4088345FBA2EFE"),
            ["ggml-small.bin"] = (487601967, "1BE3A9B2063867B937E64E2EC7483364A79917E157FA98C5D94B5C1FFFEA987B"),
            [FullModelName] = (3095033483, "64D182B440B98D5203C4F9BD541544D84C605196C4F7B845DFA11FB23594D1E2")
        };

    public async Task<(AppSettings Settings, bool Restored)> LoadSettingsAsync(SettingsStore store)
    {
        JsonObject? json;
        using (var current = TryOpenRead(store.SettingsPath))
            json = current is null ? null : await ReadSettingsObjectAsync(current, store.SettingsPath);
        var settings = json is null ? null : SettingsStore.Deserialize(json);
        var selected = settings?.LocalWhisperModelFile?.Trim();
        if (!string.IsNullOrEmpty(selected) &&
            (selected != FullModelName || json!.ContainsKey(nameof(AppSettings.LocalWhisperRequireCuda))))
            return (settings!, false);

        var backupPath = Path.Combine(reserveDirectory, "settings.json");
        using var backup = TryOpenRead(backupPath);
        if (backup is null)
        {
            if (settings is not null && (!string.IsNullOrEmpty(selected) || !File.Exists(Path.Combine(reserveDirectory, FullModelName))))
                return (settings, false);
            if (!HasReservedWhisperModel()) return (settings ?? new AppSettings(), false);
            throw new FileNotFoundException("Gesicherte Blitztext-Einstellungen fehlen: " + backupPath, backupPath);
        }

        var backupSettings = SettingsStore.Deserialize(await ReadSettingsObjectAsync(backup, backupPath));
        if (string.IsNullOrWhiteSpace(backupSettings.LocalWhisperModelFile) &&
            File.Exists(Path.Combine(reserveDirectory, FullModelName)) && string.IsNullOrEmpty(selected))
            throw new InvalidDataException("Die Modellauswahl fehlt in der vorhandenen Whisper-Modellreserve: " + backupPath);
        if (settings is null)
        {
            backup.Position = 0;
            await CopyAtomicallyAsync(backup, store.SettingsPath, overwrite: false);
            return (backupSettings, true);
        }

        if (!string.Equals(backupSettings.LocalWhisperModelFile?.Trim(), FullModelName, StringComparison.Ordinal))
            return (settings, false);

        settings.LocalWhisperModelFile = FullModelName;
        settings.LocalWhisperRequireCuda = backupSettings.LocalWhisperRequireCuda;
        json![nameof(AppSettings.LocalWhisperModelFile)] = settings.LocalWhisperModelFile;
        json[nameof(AppSettings.LocalWhisperRequireCuda)] = settings.LocalWhisperRequireCuda;
        using var updated = new MemoryStream(Encoding.UTF8.GetBytes(json.ToJsonString(new JsonSerializerOptions { WriteIndented = true })));
        await CopyAtomicallyAsync(updated, store.SettingsPath, overwrite: true);
        return (settings, true);
    }

    private bool HasReservedWhisperModel()
    {
        try { return Directory.EnumerateFiles(reserveDirectory, "ggml-*.bin", SearchOption.TopDirectoryOnly).Any(); }
        catch (DirectoryNotFoundException) { return false; }
    }

    private static async Task<JsonObject> ReadSettingsObjectAsync(FileStream stream, string path)
    {
        try
        {
            return await JsonNode.ParseAsync(stream) as JsonObject
                ?? throw new InvalidDataException("Blitztext-Einstellungen enthalten kein JSON-Objekt: " + path);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("Blitztext-Einstellungen sind ungültig: " + path, ex);
        }
    }


    public async Task<bool> RestoreOrValidateModelAsync(string modelPath)
    {
        var modelName = Path.GetFileName(modelPath);
        var models = verifiedModels ?? DefaultModels;
        var knownModel = models.TryGetValue(modelName, out var expected);
        var backupPath = Path.Combine(reserveDirectory, modelName);
        try
        {
            LocalWhisperModels.ValidateModel(modelPath);
            if (knownModel && new FileInfo(modelPath).Length != expected.Length)
                throw new InvalidDataException("Lokales Whisper-Modell hat eine unerwartete Dateigröße: " + modelPath);
            return false;
        }
        catch (Exception ex) when (knownModel && File.Exists(backupPath) && (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException))
        {
            using var backup = TryOpenRead(backupPath)
                ?? throw new FileNotFoundException("Lokales Whisper-Modell fehlt oder ist beschädigt. Keine Sicherung gefunden: " + backupPath, backupPath, ex);
            if (backup.Length != expected.Length ||
                !string.Equals(Convert.ToHexString(await SHA256.HashDataAsync(backup)), expected.Sha256,
                    StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Gesichertes Whisper-Modell stimmt nicht mit der Prüfsumme überein: " + backupPath);

            backup.Position = 0;
            await CopyAtomicallyAsync(backup, modelPath, overwrite: true);
            LocalWhisperModels.ValidateModel(modelPath);
            return true;
        }
    }

    private static FileStream? TryOpenRead(string path)
    {
        try { return File.OpenRead(path); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    private static async Task CopyAtomicallyAsync(Stream source, string destination, bool overwrite)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(destination))!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".restore");
        try
        {
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await source.CopyToAsync(output);
                await output.FlushAsync();
            }

            File.Move(temporary, destination, overwrite);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
