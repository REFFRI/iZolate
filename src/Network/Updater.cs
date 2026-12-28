using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

sealed class UpdateManifest
{
    [JsonIgnore] public string? Envelope { get; set; }
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("publishedAt")] public string PublishedAt { get; set; } = "";
    [JsonPropertyName("notes")] public string Notes { get; set; } = "";
    [JsonPropertyName("fullUrl")] public string FullUrl { get; set; } = "";
    [JsonPropertyName("fullSha256")] public string FullSha256 { get; set; } = "";
    [JsonPropertyName("fullSize")] public long FullSize { get; set; }
    [JsonPropertyName("coreVersion")] public string CoreVersion { get; set; } = "";
    [JsonPropertyName("flowsealVersion")] public string FlowsealVersion { get; set; } = "";
}

static partial class Updater
{
    public const string CurrentVersion = "2.3.8";
    public const string CoreVersion = "1.14.11-iz238";
    public static readonly string[] ManifestUrls =
    {
        "https://usecommunity.world/izolate/manifest.json",
        "https://82-41-137-217.sslip.io/izolate/manifest.json"
    };
    public const string CurrentReleaseNotes =
        "Обновлено сетевое ядро. Добавлены проверка подписи обновлений, резервная копия приложения и диагностика блокировок.";


    public static bool IsNewer(string remoteVersion, string localVersion = CurrentVersion)
    {
        if (!Version.TryParse(remoteVersion.Trim().TrimStart('v', 'V'), out var remote)) return false;
        if (!Version.TryParse(localVersion.Trim().TrimStart('v', 'V'), out var local)) return false;
        static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        return Normal(remote) > Normal(local);
    }

}

public partial class Board
{
    bool updateBusy;
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };

    void StartUpdateChecks()
    {
        UpdateSwap.SignalWhenReady(this);
        if (Environment.GetCommandLineArgs().Contains("--just-updated"))
        {
            Dispatcher.BeginInvoke(DispatcherPriority.ContextIdle, new Action(ShowJustUpdatedPopup));
        }
        updateTimer.Tick += (_, _) => { if (plan.AutoUpdate) _ = CheckAndAutoUpdateAsync(startup: false); };
        Closed += (_, _) => updateTimer.Stop();
        updateTimer.Start();
        if (plan.AutoUpdate) _ = CheckAndAutoUpdateAsync(startup: true);
    }

    void ShowJustUpdatedPopup()
    {
        if (sampleData || exiting) return;
        string key = "whatsnew:" + Updater.CurrentVersion;
        if (plan.MutedPrompts.Contains(key)) return;

        var w = Dialog($"Обновление установлено · v{Updater.CurrentVersion}", out var body);
        var lead = T("iZolate успешно обновлён до версии " + Updater.CurrentVersion, 15, "#008979", true);
        lead.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(lead);

        var notes = Note(Updater.CurrentReleaseNotes);
        notes.FontSize = 14;
        notes.LineHeight = 22;
        notes.Foreground = B("#19253A");
        notes.Margin = new Thickness(0, 0, 0, 18);
        body.Children.Add(notes);

        var mute = MuteBox();
        body.Children.Add(mute);

        var ok = Btn("Отлично", w.Close, true);
        ok.IsDefault = true;
        ok.HorizontalAlignment = HorizontalAlignment.Right;
        body.Children.Add(ok);
        w.Closed += (_, _) => { if (mute.IsChecked == true) RememberPrompt(key); };
        w.ShowDialog();
    }

    async void InstallAvailableUpdateClick(object sender, RoutedEventArgs e)
    {
        await CheckUpdatesInteractiveAsync();
    }

    async Task CheckAndAutoUpdateAsync(bool startup)
    {
        if (sampleData || updateBusy || exiting || !plan.AutoUpdate) return;
        if (startup) await Task.Delay(1200);
        if (exiting || updateBusy || !plan.AutoUpdate) return;
        updateBusy = true;
        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        try
        {
            var manifest = await Updater.FetchManifestAsync(cts.Token);
            if (exiting) return;
            bool newer = Updater.IsNewer(manifest.Version);
            if (!plan.AutoUpdate) return;
            availableVersion.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            availableVersion.Content = newer ? $"⬇ Обновить до v{manifest.Version}" : "";
            if(newer && !busy) tip.Text = $"Доступна подписанная версия {manifest.Version}. Для установки нажми кнопку в шапке.";
            Health.Update = manifest.Envelope == null ? "Сервер пока публикует предыдущую версию." : "Подпись манифеста проверена.";
        }
        catch (Exception ex)
        {
            Health.Update = Health.UpdateFailure(ex);
            if(!busy && ex is InvalidDataException or CryptographicException)
                tip.Text = Health.Update;
        }
        finally {updateBusy=false;}
    }

    Task CheckUpdatesInteractiveAsync()
    {
        if (updateBusy) { Notice("Проверка обновлений уже выполняется."); return Task.CompletedTask; }
        updateBusy = true;
        var w = Dialog("Обновление iZolate", out var body);
        var state = Note($"Текущая версия: {Updater.CurrentVersion}\nПроверяю сервер обновлений usecommunity.world…");
        body.Children.Add(state);
        var actionRow = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
        var closeBtn = Btn("Закрыть", w.Close);
        Put(actionRow, closeBtn, Dock.Right);
        body.Children.Add(actionRow);

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(10));
        w.Closed += (_, _) => cts.Cancel();

        w.ContentRendered += async (_, _) =>
        {
            try
            {
                var manifest = await Updater.FetchManifestAsync(cts.Token);
                bool newer = Updater.IsNewer(manifest.Version);
                Health.Update = manifest.Envelope == null ? "На сервере предыдущая версия." : "Подпись манифеста проверена.";
                availableVersion.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
                availableVersion.Content = newer ? $"⬇ Обновить до v{manifest.Version}" : "";
                if (!newer)
                {
                    state.Text = $"Установлена актуальная версия iZolate v{Updater.CurrentVersion}.\nНовых обновлений нет.";
                    return;
                }

                string sizeHint = $"подпись проверена, {manifest.FullSize / 1048576.0:F1} МБ";
                state.Text = $"Доступна новая версия v{manifest.Version} ({sizeHint})."
                    + (string.IsNullOrWhiteSpace(manifest.Notes) ? "" : "\n\nЧто нового:\n" + manifest.Notes);

                if(Engine.Started) state.Text += "\nПри установке туннель остановится, приложение перезапустится.";
                var installBtn = Btn("Скачать и обновить", () => { }, true);
                Put(actionRow, installBtn, Dock.Right);
                installBtn.Click += async (_, _) =>
                {
                    installBtn.IsEnabled = false;
                    try
                    {
                        var stageDir = await Task.Run(() => Updater.DownloadAsync(
                            manifest,
                            msg => Dispatcher.BeginInvoke(new Action(() => state.Text = msg)),
                            cts.Token));
                        if(cts.IsCancellationRequested || exiting) { UpdateSwap.Discard(stageDir); return; }
                        closeBtn.IsEnabled=false;
                        state.Text="Проверяю новую версию перед заменой…";
                        await UpdateSwap.Launch(stageDir, () => { if(Engine.Started) Engine.Stop(plan); }, cts.Token);
                        exiting=true; w.Close(); Close();
                    }
                    catch (OperationCanceledException) when(cts.IsCancellationRequested && !w.IsVisible) { return; }
                    catch (OperationCanceledException)
                    {
                        closeBtn.IsEnabled=true;
                        state.Text="Истекло время ожидания. Закрой окно и повтори проверку.";
                    }
                    catch (Exception ex)
                    {
                        closeBtn.IsEnabled=true;
                        state.Text = Health.Update = Health.UpdateFailure(ex);
                        installBtn.IsEnabled = true;
                    }
                };
            }
            catch (OperationCanceledException) when(!w.IsVisible) { return; }
            catch (Exception ex)
            {
                state.Text = Health.Update = Health.UpdateFailure(ex);
            }
        };

        try { w.ShowDialog(); }
        finally { updateBusy = false; }
        return Task.CompletedTask;
    }
}
