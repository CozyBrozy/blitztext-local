using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Blitztext.Core.Conversation;
using Blitztext.Core.Settings;
using Blitztext.Core.Transcription;
using Blitztext.Windows.Platform;
namespace Blitztext.Windows;

public partial class ConversationWindow : Window
{
    private readonly AppSettings settings;
    private readonly ConversationProcessor processor;
    private readonly Func<bool> acquire;
    private readonly Action release;
    private ConversationRecorder? recorder;
    private LiveConversationWorker? worker;
    private ConversationTranscriptFile? transcript;
    private CancellationTokenSource? stopPolling;
    private Task? liveTask;
    private SpeakerJob? speakerJob;
    private bool busy;
    private bool processingOnly;
    private DateTimeOffset started;
    private string? captureFailure;
    private string? savedTranscriptPath;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    public static string OutputFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BlitztextLocal", "conversations");
    public ConversationWindow(AppSettings settings, ConversationProcessor processor, Func<bool> acquire, Action release)
    {
        InitializeComponent();
        SpeakerCountBox.Items.Add("Automatisch");
        foreach (var count in Enumerable.Range(1, 32)) SpeakerCountBox.Items.Add(count);
        SpeakerCountBox.SelectedIndex = 0;
        this.settings = settings;
        this.processor = processor;
        this.acquire = acquire;
        this.release = release;
        timer.Tick += (_, _) => StatusText.Text = processingOnly
            ? $"Aufnahme beendet. Transkript wird fertiggestellt. Rückstand ca. {worker?.Backlog.TotalSeconds ?? 0:0} s. Bitte bis Fertig warten."
            : $"Aufnahme läuft: {(DateTimeOffset.Now - started):hh\\:mm\\:ss}. Rückstand ca. {worker?.Backlog.TotalSeconds ?? 0:0} s.";
        Closing += (_, e) =>
        {
            if (!busy) return;
            e.Cancel = true;
            StatusText.Text = "Bitte erst stoppen und die letzten Abschnitte abwarten. Minimieren ist möglich.";
        };
        var mic = AudioRecorder.AvailableDevices().FirstOrDefault(d => d.Index == settings.AudioInputDeviceNumber)?.Name;
        var output = ConversationRecorder.Outputs().FirstOrDefault(d => d.Id == settings.ConversationOutputDeviceId)?.Name;
        SetDevices(mic ?? "Nicht verfügbar", output ?? "Nicht verfügbar");
        RefreshHistory();
        if (App.CudaStartupError is { } cudaError) StatusText.Text = cudaError;
    }
    private async void Record_Click(object sender, RoutedEventArgs e)
    {
        if (!RecordButton.IsEnabled) return;
        RecordButton.IsEnabled = false;
        try
        {
            if (recorder is null)
            {
                if (busy) return;
                if (App.CudaStartupError is { } cudaError)
                {
                    StatusText.Text = cudaError;
                    return;
                }
                try { LocalWhisperModels.ValidateModel(App.ConversationModelPath); }
                catch (Exception ex)
                {
                    AppLog.Write("Conversation model preflight failed: " + ex);
                    StatusText.Text = ex.Message;
                    return;
                }
                if (!acquire()) { StatusText.Text = "Eine andere Aufnahme oder Verarbeitung läuft bereits."; return; }
                busy = true;
                processingOnly = false;
                captureFailure = null;
                speakerJob = null;
                ReviewPanel.IsEnabled = false;
                ReviewPanel.IsExpanded = false;
                TurnBox.ItemsSource = null;
                TranscriptBox.Clear();
                SavedText.Text = "";
                SetTranscriptLink(null);
                RenameButton.IsEnabled = false;
                TranscriptTitleBox.Clear();
                try
                {
                    recorder = new ConversationRecorder();
                    recorder.CaptureFailed += (_, error) => Dispatcher.BeginInvoke(new Action(() => FailAndStop(error)));
                    started = DateTimeOffset.Now;
                    recorder.Start(settings.AudioInputDeviceNumber, settings.ConversationOutputDeviceId);
                    Directory.CreateDirectory(OutputFolder);
                    var file = Path.Combine(OutputFolder, $"Gespräch-{started:yyyy-MM-dd-HHmmss}-{Guid.NewGuid().ToString("N")[..6]}.md");
                    var header = $"# Gespräch {started:dd.MM.yyyy HH:mm:ss zzz}\n\nDu: Mikrofon ({recorder.MicrophoneName})\nAndere Teilnehmer: Computerton ({recorder.OutputName})\nZeitstempel ab Aufnahmebeginn, näherungsweise. Keine individuelle Sprechererkennung.\n";
                    transcript = new ConversationTranscriptFile(file, header);
                    await transcript.SaveAsync([]);
                    SetDevices(recorder.MicrophoneName, recorder.OutputName);
                    var detector = Path.Combine(AppContext.BaseDirectory, "ggml-silero-v5.1.2.bin");
                    worker = new LiveConversationWorker(recorder, processor, transcript, settings.Language,
                        File.Exists(detector) ? detector : null);
                    worker.Updated += text => Dispatcher.InvokeAsync(() =>
                    {
                        TranscriptBox.Text = text;
                        TranscriptBox.ScrollToEnd();
                    });
                    stopPolling = new CancellationTokenSource();
                    var activeWorker = worker;
                    var pollingToken = stopPolling.Token;
                    liveTask = Task.Run(async () =>
                    {
                        try
                        {
                            while (true)
                            {
                                await Task.Delay(TimeSpan.FromSeconds(2), pollingToken);
                                await activeWorker.ProcessAsync(false);
                            }
                        }
                        catch (OperationCanceledException) when (pollingToken.IsCancellationRequested) { }
                        catch (Exception ex)
                        {
                            _ = Dispatcher.BeginInvoke(new Action(() => FailAndStop("Live-Verarbeitung: " + ex.Message)));
                            throw;
                        }
                    });
                    RecordButton.Content = "Gespräch stoppen";
                    StatusText.Text = "Aufnahme läuft";
                    timer.Start();
                }
                catch (Exception ex)
                {
                    await EndFailedStartAsync(ex);
                }
                return;
            }
            await StopAsync();
        }
        finally
        {
            RecordButton.IsEnabled = true;
            if (captureFailure is not null && recorder is not null)
                _ = Dispatcher.BeginInvoke(new Action(() => Record_Click(this, new RoutedEventArgs())));
        }
    }
    private void FailAndStop(string error)
    {
        captureFailure ??= error;
        if (recorder is not null && RecordButton.IsEnabled) Record_Click(this, new RoutedEventArgs());
    }
    private async Task EndFailedStartAsync(Exception error)
    {
        timer.Stop();
        stopPolling?.Cancel();
        if (liveTask is not null) { try { await liveTask; } catch { } }
        var failed = recorder;
        recorder = null;
        if (failed is not null)
        {
            try { await failed.StopAsync(); } catch { }
            failed.Dispose();
            Cleanup(failed.DirectoryPath);
        }
        busy = false;
        ReviewPanel.IsEnabled = true;
        release();
        StatusText.Text = "Aufnahme konnte nicht starten: " + error.Message;
    }
    private async Task StopAsync()
    {
        int? expectedSpeakerCount = SpeakerCountBox.SelectedItem as int?;
        SpeakerCountBox.IsEnabled = false;
        processingOnly = true;
        var finished = recorder!;
        var baselineComplete = false;
        if (transcript is not null) transcript.CurrentStatus = "Verarbeitung läuft";
        stopPolling?.Cancel();
        try
        {
            StatusText.Text = "Aufnahme wird beendet. Die letzten Textabschnitte werden gespeichert ...";
            await finished.StopAsync();
            if (liveTask is not null) await liveTask;
            if (captureFailure is not null) throw new IOException(captureFailure);
            if (worker is not null) await Task.Run(() => worker.FinishAsync());
            baselineComplete = true;
            timer.Stop();
            SetTranscriptLink(transcript!.Path);
            StatusText.Text = "Transkript gespeichert. Sprecher im Computerton werden lokal zugeordnet ...";
            speakerJob = SpeakerJobs.Prepare(finished.DirectoryPath, transcript, expectedSpeakerCount);
            var result = await Task.Run(() => SpeakerJobs.RunAsync(finished.DirectoryPath));
            ShowJob(result);
            int speakers = result.Turns!.Select(t => t.Source).Distinct().Count(label =>
                label.StartsWith("Sprecher ", StringComparison.Ordinal) && int.TryParse(label.AsSpan("Sprecher ".Length), out _));
            var expected = expectedSpeakerCount.HasValue ? $" ({expectedSpeakerCount} vorgegeben)" : "";
            StatusText.Text = $"Fertig. Erkannte Stimmen im Computerton: {speakers}{expected}. Transkript gespeichert.";
        }
        catch (Exception ex) when (baselineComplete)
        {
            StatusText.Text = "Sprecherzuordnung offen: " + ex.Message;
            SavedText.Text = "Originaltranskript und Audios liegen unter " + finished.DirectoryPath +
                (speakerJob is null ? "." : ". Unter Gespräche und Sprecher prüfen erneut versuchen.");
            AppLog.Write("Sprecherzuordnung offen: " + ex.Message);
        }
        catch (Exception ex)
        {
            // Keep everything already saved. Never delete a transcript on failure.
            if (liveTask is not null) { try { await liveTask; } catch { } }
            try { if (transcript is not null) await transcript.SaveAsync([], "Unterbrochen: " + ex.Message); }
            catch { }
            StatusText.Text = "Gespräch unterbrochen: " + ex.Message + ". Bereits gespeicherter Text bleibt erhalten.";
            SavedText.Text = "Audio zur Wiederherstellung bleibt erhalten: " + finished.DirectoryPath;
        }
        finally
        {
            recorder = null;
            timer.Stop();
            finished.Dispose();
            SpeakerCountBox.SelectedIndex = 0;
            SpeakerCountBox.IsEnabled = true;
            ReviewPanel.IsEnabled = true;
            RefreshHistory();
            stopPolling?.Dispose();
            stopPolling = null;
            liveTask = null;
            busy = false;
            RenameButton.IsEnabled = File.Exists(speakerJob?.TranscriptPath ?? transcript?.Path);
            if (RenameButton.IsEnabled) SetTranscriptLink(speakerJob?.TranscriptPath ?? transcript!.Path);
            release();
            RecordButton.Content = "Gespräch starten";
        }
    }
    private static void Cleanup(string directory)
    {
        try
        {
            foreach (var file in Directory.EnumerateFiles(directory)) File.Delete(file);
            Directory.Delete(directory);
        }
        catch { }
    }
    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(TranscriptBox.Text)) System.Windows.Clipboard.SetText(TranscriptBox.Text);
    }
    private async void Rename_Click(object sender, RoutedEventArgs e)
    {
        if (busy || (speakerJob is null && transcript is null)) return;
        SetReviewBusy(true);
        try
        {
            if (speakerJob is not null)
            {
                speakerJob = await SpeakerJobs.RenameAsync(speakerJob, TranscriptTitleBox.Text);
                SetTranscriptLink(speakerJob.TranscriptPath);
                RefreshHistory();
            }
            else
            {
                transcript!.Rename(TranscriptTitleBox.Text);
                SetTranscriptLink(transcript.Path);
            }
            TranscriptTitleBox.Text = Path.GetFileNameWithoutExtension(savedTranscriptPath);
            StatusText.Text = "Transkriptname gespeichert.";
        }
        catch (Exception ex) { StatusText.Text = "Name konnte nicht gespeichert werden: " + ex.Message; }
        finally { SetReviewBusy(false); }
    }

    private void RefreshHistory()
    {
        var jobs = SpeakerJobs.List();
        HistoryBox.ItemsSource = jobs;
        HistoryBox.SelectedItem = jobs.FirstOrDefault(j => j.Directory == speakerJob?.Directory) ?? jobs.FirstOrDefault();
    }
    private void History_Opened(object sender, EventArgs e) => RefreshHistory();
    private void ShowJob(SpeakerJob job)
    {
        speakerJob = job;
        transcript = null;
        SetTranscriptLink(job.TranscriptPath);
        TranscriptTitleBox.Text = Path.GetFileNameWithoutExtension(job.TranscriptPath);
        TranscriptBox.Text = ConversationFormatter.Format(job.Complete ? job.Turns! : job.Baseline);
        TurnBox.ItemsSource = (job.Complete ? job.Turns! : []).Select(e =>
            $"{(int)e.Start.TotalHours:00}:{e.Start.Minutes:00}:{e.Start.Seconds:00}  {e.Source}: {e.Text}").ToArray();
        TurnBox.SelectedIndex = Array.FindIndex(job.Turns ?? [], e => e.Source != "Du");
        SavedText.Text = "";
        RenameButton.IsEnabled = true;
    }
    private void SetReviewBusy(bool value)
    {
        busy = value;
        ReviewPanel.IsEnabled = RecordButton.IsEnabled = !value;
        RenameButton.IsEnabled = !value && (speakerJob is not null || transcript is not null);
    }
    private async void Review_Click(object sender, RoutedEventArgs e)
    {
        if (busy || HistoryBox.SelectedItem is not SpeakerJobInfo selected) return;
        SetReviewBusy(true);
        try
        {
            StatusText.Text = "Gespräch wird geöffnet. Ausstehende Sprecherzuordnung läuft lokal ...";
            ShowJob(await Task.Run(() => SpeakerJobs.RunAsync(selected.Directory)));
            StatusText.Text = "Gespräch zur Prüfung geöffnet.";
        }
        catch (Exception ex)
        {
            try { ShowJob(await Task.Run(() => SpeakerJobs.Snapshot(selected.Directory))); }
            catch (Exception readError) { AppLog.Write("Gespräch nicht lesbar: " + readError.Message); }
            StatusText.Text = "Sprecherzuordnung offen: " + ex.Message;
        }
        finally { SetReviewBusy(false); }
    }
    private void Turn_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        var index = TurnBox.SelectedIndex;
        var source = index >= 0 && speakerJob?.Turns is { } turns && index < turns.Length ? turns[index].Source : null;
        TurnButton.IsEnabled = source is not null && source != "Du";
        SpeakerButton.IsEnabled = TurnButton.IsEnabled && source is not ("Nicht zugeordnet" or "Sprecher unklar" or "Überlappung" or "Andere Teilnehmer");
        SpeakerNameBox.Text = source ?? "";
    }
    private async void Turn_Click(object sender, RoutedEventArgs e) => await EditSpeakerAsync(false);
    private async void Speaker_Click(object sender, RoutedEventArgs e) => await EditSpeakerAsync(true);
    private async Task EditSpeakerAsync(bool all)
    {
        if (busy || speakerJob is null || TurnBox.SelectedIndex < 0) return;
        SetReviewBusy(true);
        try
        {
            ShowJob(await SpeakerJobs.EditAsync(speakerJob, TurnBox.SelectedIndex, SpeakerNameBox.Text, all));
            StatusText.Text = "Sprecherzuordnung gespeichert.";
        }
        catch (Exception ex) { StatusText.Text = "Änderung konnte nicht gespeichert werden: " + ex.Message; }
        finally { SetReviewBusy(false); }
    }
    private void SetDevices(string microphone, string output) =>
        DevicesText.Text = $"Mikrofon: {microphone}{Environment.NewLine}Computerton: {output}";

    private void SetTranscriptLink(string? path)
    {
        savedTranscriptPath = path;
        TranscriptName.Text = path is null ? "" : Path.GetFileName(path);
        TranscriptLinks.ToolTip = path;
        TranscriptLinks.Visibility = path is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OpenTranscript_Click(object sender, RoutedEventArgs e) => OpenSavedTranscript(reveal: false);
    private void RevealTranscript_Click(object sender, RoutedEventArgs e) => OpenSavedTranscript(reveal: true);

    private void OpenSavedTranscript(bool reveal)
    {
        if (savedTranscriptPath is not { } path || !File.Exists(path))
        {
            StatusText.Text = "Die Transkriptdatei ist nicht mehr vorhanden.";
            return;
        }

        try
        {
            Process.Start(reveal
                ? new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true }
                : new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex) { StatusText.Text = "Transkript konnte nicht geöffnet werden: " + ex.Message; }
    }

    private void Folder_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(OutputFolder);
        Process.Start(new ProcessStartInfo(OutputFolder) { UseShellExecute = true });
    }
}
