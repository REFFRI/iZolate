using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

sealed class UpdateManifest
{
    [JsonPropertyName("version")] public string Version { get; set; } = "";
    [JsonPropertyName("publishedAt")] public string PublishedAt { get; set; } = "";
    [JsonPropertyName("notes")] public string Notes { get; set; } = "";
    [JsonPropertyName("patchUrl")] public string PatchUrl { get; set; } = "";
    [JsonPropertyName("patchSha256")] public string PatchSha256 { get; set; } = "";
    [JsonPropertyName("patchSize")] public long PatchSize { get; set; }
    [JsonPropertyName("fullUrl")] public string FullUrl { get; set; } = "";
    [JsonPropertyName("fullSha256")] public string FullSha256 { get; set; } = "";
    [JsonPropertyName("fullSize")] public long FullSize { get; set; }
    [JsonPropertyName("coreVersion")] public string CoreVersion { get; set; } = "1.14.11-net10";
    [JsonPropertyName("flowsealVersion")] public string FlowsealVersion { get; set; } = "2.0.0";
}

static class Updater
{
    public const string CurrentVersion = "2.3.7";
    public const string CoreVersion = "1.14.11-iz235";
    public static readonly string[] ManifestUrls =
    {
        "https://usecommunity.world/izolate/manifest.json",
        "https://82-41-137-217.sslip.io/izolate/manifest.json"
    };
    public const string CurrentReleaseNotes =
        "В левом меню появилась вкладка «iZolate VPN» с кнопкой перехода в Telegram к @izolate_bot.";

    static readonly string WorkRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iZolate-2.3.7", "updates");

    public static bool IsNewer(string remoteVersion, string localVersion = CurrentVersion)
    {
        if (!Version.TryParse(remoteVersion.Trim().TrimStart('v', 'V'), out var remote)) return false;
        if (!Version.TryParse(localVersion.Trim().TrimStart('v', 'V'), out var local)) return false;
        static Version Normal(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
        return Normal(remote) > Normal(local);
    }

    public static bool CanUsePatch(UpdateManifest m, string baseDir)
    {
        if (string.IsNullOrWhiteSpace(m.PatchUrl) || string.IsNullOrWhiteSpace(m.PatchSha256)) return false;
        if (!string.Equals(m.CoreVersion, CoreVersion, StringComparison.OrdinalIgnoreCase)) return false;
        if (!string.Equals(m.FlowsealVersion, ZapProfile.Version, StringComparison.OrdinalIgnoreCase)) return false;
        string[] requiredBase =
        {
            "coreclr.dll",
            "PresentationFramework.dll",
            "sing-box.exe",
            "libcronet.dll",
            "Recovery.cmd",
            Path.Combine("Flowseal", "bin", "winws2.exe")
        };
        return requiredBase.All(rel => File.Exists(Path.Combine(baseDir, rel)));
    }

    public static async Task<UpdateManifest> FetchManifestAsync(CancellationToken ct, string? customUrl = null)
    {
        var urls = customUrl != null ? new[] { customUrl } : ManifestUrls;
        Exception? lastError = null;
        foreach (var baseUrl in urls)
        {
            try
            {
                using var handler = new HttpClientHandler { AllowAutoRedirect = true };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(8), MaxResponseContentBufferSize = 262144 };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("iZolate/" + CurrentVersion);
                client.DefaultRequestHeaders.CacheControl = new System.Net.Http.Headers.CacheControlHeaderValue { NoCache = true, NoStore = true };
                var json = await client.GetStringAsync(baseUrl + "?t=" + DateTimeOffset.UtcNow.ToUnixTimeSeconds(), ct);
                var manifest = JsonSerializer.Deserialize<UpdateManifest>(json) ?? throw new FormatException("Пустой манифест обновления.");
                if (!Version.TryParse(manifest.Version.Trim().TrimStart('v', 'V'), out _))
                    throw new FormatException("Некорректная версия в манифесте обновления.");
                return manifest;
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                lastError = ex;
            }
        }
        throw lastError ?? new IOException("Сервер обновлений недоступен.");
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(filePath);
        return Convert.ToHexString(sha.ComputeHash(fs));
    }

    public static void ExtractVerifiedZip(string zipPath, string expectedSha256, string stageDir)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256) || expectedSha256.Length != 64)
            throw new InvalidDataException("Отсутствует SHA-256 пакета обновления.");
        var actual = ComputeSha256Hex(zipPath);
        if (!string.Equals(actual, expectedSha256.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Контрольная сумма SHA-256 пакета обновления не совпала.");

        if (Directory.Exists(stageDir)) Directory.Delete(stageDir, true);
        Directory.CreateDirectory(stageDir);
        string fullStageRoot = Path.GetFullPath(stageDir) + Path.DirectorySeparatorChar;

        using var archive = ZipFile.OpenRead(zipPath);
        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.FullName)) continue;
            string destPath = Path.GetFullPath(Path.Combine(stageDir, entry.FullName));
            if (!destPath.StartsWith(fullStageRoot, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Недопустимый путь внутри архива обновления.");
            if (entry.FullName.EndsWith("/") || entry.FullName.EndsWith("\\"))
            {
                Directory.CreateDirectory(destPath);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            entry.ExtractToFile(destPath, overwrite: true);
        }
        if (!File.Exists(Path.Combine(stageDir, "iZolate.exe")))
            throw new InvalidDataException("Пакет обновления не содержит iZolate.exe.");
    }

    public static async Task<string> DownloadAndStageAsync(UpdateManifest manifest, string baseDir, Action<string>? onProgress, CancellationToken ct)
    {
        bool patch = CanUsePatch(manifest, baseDir);
        string url = patch ? manifest.PatchUrl : manifest.FullUrl;
        string sha = patch ? manifest.PatchSha256 : manifest.FullSha256;
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Сервер не вернул защищённую HTTPS-ссылку обновления.");

        Directory.CreateDirectory(WorkRoot);
        string verClean = string.Concat(manifest.Version.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-'));
        string zipPath = Path.Combine(WorkRoot, $"iZolate-{verClean}-{(patch ? "patch" : "full")}.zip");
        string stageDir = Path.Combine(WorkRoot, $"stage-{verClean}");

        if (File.Exists(zipPath) && string.Equals(ComputeSha256Hex(zipPath), sha.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            onProgress?.Invoke("Проверяю скачанный пакет…");
            ExtractVerifiedZip(zipPath, sha, stageDir);
            return stageDir;
        }

        string tmpPath = zipPath + ".part";
        using (var client = new HttpClient { Timeout = TimeSpan.FromMinutes(4) })
        {
            client.DefaultRequestHeaders.UserAgent.ParseAdd("iZolate/" + CurrentVersion);
            using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? (patch ? manifest.PatchSize : manifest.FullSize);
            await using (var src = await resp.Content.ReadAsStreamAsync(ct))
            await using (var dst = File.Create(tmpPath))
            {
                byte[] buf = new byte[65536];
                long readTotal = 0;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await dst.WriteAsync(buf.AsMemory(0, n), ct);
                    readTotal += n;
                    if (total > 0)
                        onProgress?.Invoke($"Скачивание обновления v{manifest.Version}: {readTotal * 100 / total}% ({readTotal / 1048576.0:F1} МБ)");
                    else
                        onProgress?.Invoke($"Скачивание обновления v{manifest.Version}: {readTotal / 1048576.0:F1} МБ");
                }
            }
        }

        File.Move(tmpPath, zipPath, overwrite: true);
        onProgress?.Invoke("Проверка SHA-256 и распаковка…");
        try
        {
            ExtractVerifiedZip(zipPath, sha, stageDir);
        }
        catch
        {
            try { File.Delete(zipPath); } catch { }
            throw;
        }
        return stageDir;
    }

    public static void CleanupOldSwapArtifacts(string baseDir)
    {
        try
        {
            string oldDir = Path.Combine(baseDir, ".old_running");
            if (Directory.Exists(oldDir)) Directory.Delete(oldDir, true);
        }
        catch { }
    }

    public static void LaunchSwapScript(string stageDir, string targetDir, int waitPid)
    {
        Directory.CreateDirectory(WorkRoot);
        string scriptPath = Path.Combine(WorkRoot, "apply-update.ps1");
        string backupDir = Path.Combine(WorkRoot, "rollback-backup");
        // A portable ZIP wraps the runtime in App. Patches and older ZIPs are flat.
        string payload = Path.Combine(stageDir, "App");
        if (File.Exists(Path.Combine(payload, "iZolate.exe")) && File.Exists(Path.Combine(payload, "iZolate.dll")))
            stageDir = payload;
        string escapedStage = stageDir.Replace("'", "''");
        string escapedTarget = Path.TrimEndingDirectorySeparator(targetDir).Replace("'", "''");
        string escapedBackup = backupDir.Replace("'", "''");

        string script = $@"
$ErrorActionPreference = 'Stop'
$pidToWait = {waitPid}
for ($i = 0; $i -lt 60; $i++) {{
    if (-not (Get-Process -Id $pidToWait -ErrorAction SilentlyContinue)) {{ break }}
    Start-Sleep -Milliseconds 350
}}
Start-Sleep -Milliseconds 300
$stage = '{escapedStage}'
$target = '{escapedTarget}'
$backup = '{escapedBackup}'
if (Test-Path -LiteralPath $backup) {{ Remove-Item -LiteralPath $backup -Recurse -Force -ErrorAction SilentlyContinue }}
New-Item -ItemType Directory -Force -Path $backup | Out-Null
foreach ($coreFile in @('iZolate.exe','iZolate.dll','iZolate.deps.json','iZolate.runtimeconfig.json','Guard.exe','Probe.exe')) {{
    $srcFile = Join-Path $target $coreFile
    if (Test-Path -LiteralPath $srcFile) {{ Copy-Item -LiteralPath $srcFile -Destination (Join-Path $backup $coreFile) -Force }}
}}
$copied = $false
for ($attempt = 0; $attempt -lt 10; $attempt++) {{
    try {{
        Copy-Item -Path (Join-Path $stage '*') -Destination $target -Recurse -Force
        $copied = $true
        break
    }} catch {{
        if ($attempt -eq 9) {{
            Copy-Item -Path (Join-Path $backup '*') -Destination $target -Recurse -Force -ErrorAction SilentlyContinue
            throw
        }}
        Start-Sleep -Milliseconds 500
    }}
}}
if ($copied) {{
    Remove-Item -LiteralPath $stage -Recurse -Force -ErrorAction SilentlyContinue
}}
Start-Process -FilePath (Join-Path $target 'iZolate.exe') -ArgumentList '--just-updated' -WorkingDirectory $target
";
        File.WriteAllText(scriptPath, script, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var psi = new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-ExecutionPolicy");
        psi.ArgumentList.Add("Bypass");
        psi.ArgumentList.Add("-File");
        psi.ArgumentList.Add(scriptPath);
        Process.Start(psi);
    }
}

public partial class Board
{
    bool updateBusy;
    UpdateManifest? pendingManifest;
    string? pendingStageDir;
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(6) };

    void StartUpdateChecks()
    {
        Updater.CleanupOldSwapArtifacts(AppContext.BaseDirectory);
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
        if (pendingManifest != null && pendingStageDir != null && Directory.Exists(pendingStageDir))
        {
            PromptAndInstallStagedUpdate(pendingManifest, pendingStageDir, autoCountdown: false);
            return;
        }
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
            if (!newer || pendingManifest?.Version != manifest.Version)
            {
                pendingManifest = null;
                pendingStageDir = null;
            }
            availableVersion.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
            availableVersion.Content = newer ? $"⬇ Обновить до v{manifest.Version}" : "";
            if (!newer) return;

            pendingManifest = manifest;
            if (plan.MutedPrompts.Contains("skip-update:" + manifest.Version)) return;

            if (!busy) tip.Text = $"Доступно обновление iZolate v{manifest.Version} — скачиваю в фоне…";
            var stageDir = await Task.Run(() => Updater.DownloadAndStageAsync(
                manifest,
                AppContext.BaseDirectory,
                msg => Dispatcher.BeginInvoke(new Action(() => { if (!busy) tip.Text = msg; })),
                cts.Token));

            if (exiting) return;
            pendingStageDir = stageDir;
            availableVersion.Content = $"⬇ Перезапустить в v{manifest.Version}";

            if (!Engine.Started && !busy && openDialogs == 0 && IsVisible)
            {
                PromptAndInstallStagedUpdate(manifest, stageDir, autoCountdown: startup);
            }
            else if (!busy)
            {
                tip.Text = $"Обновление v{manifest.Version} скачано и проверено — нажми кнопку в шапке для установки.";
            }
        }
        catch
        {
            // Quiet in background if offline
        }
        finally
        {
            updateBusy = false;
        }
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

        using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        w.Closed += (_, _) => cts.Cancel();

        w.ContentRendered += async (_, _) =>
        {
            try
            {
                var manifest = await Updater.FetchManifestAsync(cts.Token);
                bool newer = Updater.IsNewer(manifest.Version);
                if (!newer || pendingManifest?.Version != manifest.Version)
                {
                    pendingManifest = null;
                    pendingStageDir = null;
                }
                availableVersion.Visibility = newer ? Visibility.Visible : Visibility.Collapsed;
                availableVersion.Content = newer ? $"⬇ Обновить до v{manifest.Version}" : "";
                if (!newer)
                {
                    state.Text = $"Установлена актуальная версия iZolate v{Updater.CurrentVersion}.\nНовых обновлений нет.";
                    return;
                }

                pendingManifest = manifest;
                bool fast = Updater.CanUsePatch(manifest, AppContext.BaseDirectory);
                string sizeHint = fast && manifest.PatchSize > 0
                    ? $"быстрый пакет {manifest.PatchSize / 1048576.0:F1} МБ"
                    : manifest.FullSize > 0 ? $"полный архив {manifest.FullSize / 1048576.0:F1} МБ" : "пакет обновления";
                state.Text = $"Доступна новая версия v{manifest.Version} ({sizeHint})."
                    + (string.IsNullOrWhiteSpace(manifest.Notes) ? "" : "\n\nЧто нового:\n" + manifest.Notes);

                var installBtn = Btn("Скачать и обновить", () => { }, true);
                Put(actionRow, installBtn, Dock.Right);
                installBtn.Click += async (_, _) =>
                {
                    installBtn.IsEnabled = false;
                    try
                    {
                        var stageDir = await Task.Run(() => Updater.DownloadAndStageAsync(
                            manifest,
                            AppContext.BaseDirectory,
                            msg => Dispatcher.BeginInvoke(new Action(() => state.Text = msg)),
                            cts.Token));
                        pendingStageDir = stageDir;
                        w.Close();
                        ApplyUpdateAndRestart(stageDir);
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception ex)
                    {
                        state.Text = "Не удалось скачать обновление: " + ex.Message;
                        installBtn.IsEnabled = true;
                    }
                };
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                state.Text = "Не удалось проверить обновления на сервере.\n" + ex.Message;
            }
        };

        try { w.ShowDialog(); }
        finally { updateBusy = false; }
        return Task.CompletedTask;
    }

    void PromptAndInstallStagedUpdate(UpdateManifest manifest, string stageDir, bool autoCountdown)
    {
        string skipKey = "skip-update:" + manifest.Version;
        if (autoCountdown)
        {
            var w = Dialog($"Вышло обновление · v{manifest.Version}", out var body);
            int sec = 5;
            bool install = false;
            var info = Note("");
            body.Children.Add(info);
            if (!string.IsNullOrWhiteSpace(manifest.Notes))
                body.Children.Add(Note(manifest.Notes));
            var mute = MuteBox();
            body.Children.Add(mute);
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            Put(row, Btn("Отложить", () => { install = false; w.Close(); }), Dock.Left);
            Put(row, Btn("Обновить сейчас", () => { install = true; w.Close(); }, true), Dock.Right);
            body.Children.Add(row);
            void TickText() => info.Text = $"Новая версия v{manifest.Version} скачана и проверена по SHA-256.\nАвтоматический перезапуск через {sec} с…";
            TickText();
            var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            mute.Checked += (_, _) => t.Stop();
            t.Tick += (_, _) => { sec--; if (sec <= 0) { install = true; w.Close(); } else TickText(); };
            t.Start();
            try { w.ShowDialog(); } finally { t.Stop(); }
            if (install) ApplyUpdateAndRestart(stageDir);
            else
            {
                if (mute.IsChecked == true) RememberPrompt(skipKey);
                tip.Text = $"Обновление v{manifest.Version} готово — нажми кнопку в шапке для установки.";
            }
            return;
        }

        string warn = Engine.Started
            ? $"Обновление v{manifest.Version} скачано и проверено.\n\nТуннель будет остановлен на время перезапуска iZolate."
            : $"Обновление v{manifest.Version} готово к установке. Перезапустить iZolate сейчас?";
        if (Ask(warn, $"Обновить до v{manifest.Version}?", "Обновить"))
            ApplyUpdateAndRestart(stageDir);
    }

    void ApplyUpdateAndRestart(string stageDir)
    {
        try
        {
            if (Engine.Started) Engine.Stop(plan);
            Updater.LaunchSwapScript(stageDir, AppContext.BaseDirectory, Environment.ProcessId);
            exiting = true;
            Close();
        }
        catch (Exception ex)
        {
            Error(ex);
        }
    }
}
