using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Blitztext.Core;

namespace Blitztext.Core.Settings;

public sealed class SettingsStore(string? settingsPath = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public string SettingsPath { get; } = settingsPath ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "Blitztext",
        "settings.json");

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await using var stream = File.OpenRead(SettingsPath);
            var settings = await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken);
            return Normalize(settings ?? new AppSettings());
        }
        catch (FileNotFoundException) { return new AppSettings(); }
        catch (DirectoryNotFoundException) { return new AppSettings(); }
    }

    internal static AppSettings Deserialize(JsonObject json) =>
        Normalize(json.Deserialize<AppSettings>(JsonOptions)!);

    // The dialog does not own the model selection. Keep the current on-disk
    // selection when a quality setup ran after the dialog was opened.
    public async Task SaveDialogAsync(AppSettings settings)
    {
        JsonObject json;
        try
        {
            await using var stream = File.OpenRead(SettingsPath);
            json = await JsonNode.ParseAsync(stream) as JsonObject
                ?? throw new InvalidDataException("Blitztext-Einstellungen enthalten kein JSON-Objekt.");
        }
        catch (FileNotFoundException) { await SaveAsync(settings); return; }
        catch (DirectoryNotFoundException) { await SaveAsync(settings); return; }

        var edited = JsonSerializer.SerializeToNode(settings, JsonOptions)!.AsObject();
        foreach (var key in new[] { nameof(settings.Language), nameof(settings.ConversationOutputDeviceId),
            nameof(settings.AudioInputDeviceNumber), nameof(settings.WorkflowHotkeys), nameof(settings.AutoPaste),
            nameof(settings.HotkeyMode) })
            json[key] = edited[key]?.DeepClone();
        await WriteAsync(json, CancellationToken.None);
    }

    public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) =>
        WriteAsync(Normalize(settings), cancellationToken);

    private async Task WriteAsync<T>(T value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var destination = Path.GetFullPath(SettingsPath);
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, value, JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        settings.Language = string.IsNullOrWhiteSpace(settings.Language) ? "de" : settings.Language.Trim();
        settings.WorkflowHotkeys ??= AppSettings.DefaultHotkeys();
        foreach (var (type, hotkey) in AppSettings.DefaultHotkeys())
        {
            if (!settings.WorkflowHotkeys.ContainsKey(type) || string.IsNullOrWhiteSpace(settings.WorkflowHotkeys[type]))
            {
                settings.WorkflowHotkeys[type] = hotkey;
            }
        }

        settings.CustomTerms ??= [];
        settings.TextImprovement ??= new TextImprovementSettings();
        settings.DampfAblassen ??= new DampfAblassenSettings();
        if (PromptBuilder.ShouldReplaceLegacyDampfPrompt(settings.DampfAblassen.SystemPrompt))
        {
            settings.DampfAblassen.SystemPrompt = PromptBuilder.DefaultDampfAblassenPrompt;
        }

        settings.EmojiText ??= new EmojiTextSettings();
        settings.TranscriptionModel = string.IsNullOrWhiteSpace(settings.TranscriptionModel)
            ? "gpt-4o-mini-transcribe"
            : settings.TranscriptionModel.Trim();
        settings.RewriteModel = string.IsNullOrWhiteSpace(settings.RewriteModel)
            ? "gpt-4o-mini"
            : settings.RewriteModel.Trim();
        if (settings.AudioInputDeviceNumber < 0)
        {
            settings.AudioInputDeviceNumber = 0;
        }

        return settings;
    }
}
