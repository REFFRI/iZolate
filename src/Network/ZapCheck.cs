using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

sealed record ZapBenchResult(string Preset, bool YoutubeWeb, bool YoutubeMedia, bool Discord, int AvgMs, string Error = "")
{
    public int Score => (YoutubeWeb ? 1 : 0) + (YoutubeMedia ? 1 : 0) + (Discord ? 1 : 0);
    public string Detail => Error != "" ? Error :
        $"YouTube {(YoutubeWeb ? "✓" : "✕")}   ·   Видео CDN {(YoutubeMedia ? "✓" : "✕")}   ·   Discord {(Discord ? "✓" : "✕")}" +
        (Score > 0 ? $"   ·   {AvgMs} мс" : "");
}

static class ZapBench
{
    public static readonly string[] QuickPresets =
    {
        "general.bat",
        "general (ALT).bat",
        "general (ALT2).bat",
        "general (ALT3).bat",
        "general (ALT6).bat",
        "general (ALT11).bat",
        "general (FAKE TLS AUTO).bat",
        "general (SIMPLE FAKE).bat"
    };

    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string? n);
    [DllImport("kernel32")] static extern bool SetInformationJobObject(IntPtr h, int cls, byte[] buf, int size);
    [DllImport("kernel32")] static extern bool AssignProcessToJobObject(IntPtr h, IntPtr p);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);

    public static List<ZapBenchResult> Rank(IEnumerable<ZapBenchResult> items) =>
        items.OrderByDescending(x => x.Score)
             .ThenBy(x => x.Score > 0 ? x.AvgMs : int.MaxValue)
             .ThenBy(x => x.Preset != "general.bat")
             .ToList();

    static async Task<(bool ok, int ms)> ProbeUrlAsync(WebProxy proxy, string url, HttpStatusCode[] accepted, CancellationToken ct)
    {
        try
        {
            using var handler = new SocketsHttpHandler
            {
                Proxy = proxy,
                UseProxy = true,
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.Zero,
                ConnectTimeout = TimeSpan.FromSeconds(2.8)
            };
            using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3.4) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Chrome/131.0.0.0");
            client.DefaultRequestHeaders.ConnectionClose = true;
            var sw = Stopwatch.StartNew();
            using var resp = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            sw.Stop();
            return (accepted.Contains(resp.StatusCode), Math.Max(1, (int)sw.ElapsedMilliseconds));
        }
        catch
        {
            return (false, 0);
        }
    }

    public static async Task<ZapBenchResult> TestPresetAsync(string preset, CancellationToken ct)
    {
        using var gate = new ZapGate(test: false);
        IntPtr job = default;
        Process? proc = null;
        try
        {
            var scope = gate.Reserve();
            var net = ZapProfile.Read(preset);
            job = CreateJobObject(default, null);
            var info = new byte[144];
            BitConverter.GetBytes(0x2000).CopyTo(info, 16);
            if (job != IntPtr.Zero) SetInformationJobObject(job, 9, info, info.Length);

            proc = net.Program!.Launch(scope);
            if (job != IntPtr.Zero) AssignProcessToJobObject(job, proc.Handle);
            await Task.Delay(450, ct);
            if (proc.HasExited) return new ZapBenchResult(preset, false, false, false, 0, "winws2 завершился сразу после старта");

            gate.Enable(Environment.ProcessId);
            var ob = gate.Outbound();
            int port = ob["server_port"]!.GetValue<int>();
            string pass = ob["password"]!.GetValue<string>();
            var proxy = new WebProxy(new Uri($"socks5://127.0.0.1:{port}")) { Credentials = new NetworkCredential("iz", pass) };

            var ytTask = ProbeUrlAsync(proxy, "https://www.youtube.com/generate_204", new[] { HttpStatusCode.NoContent, HttpStatusCode.OK }, ct);
            var mediaTask = ProbeUrlAsync(proxy, "https://i.ytimg.com/generate_204", new[] { HttpStatusCode.NoContent, HttpStatusCode.OK }, ct);
            var dcTask = ProbeUrlAsync(proxy, "https://discord.com/api/v9/experiments", new[] { HttpStatusCode.OK, HttpStatusCode.BadRequest, HttpStatusCode.Forbidden, HttpStatusCode.TooManyRequests }, ct);

            await Task.WhenAll(ytTask, mediaTask, dcTask);
            var yt = await ytTask;
            var media = await mediaTask;
            var dc = await dcTask;

            var times = new List<int>();
            if (yt.ok) times.Add(yt.ms);
            if (media.ok) times.Add(media.ms);
            if (dc.ok) times.Add(dc.ms);
            int avg = times.Count > 0 ? (int)Math.Round(times.Average()) : 0;
            return new ZapBenchResult(preset, yt.ok, media.ok, dc.ok, avg);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return new ZapBenchResult(preset, false, false, false, 0, ex.Message);
        }
        finally
        {
            gate.Disable();
            if (proc != null)
            {
                try { if (!proc.HasExited) proc.Kill(); proc.WaitForExit(1500); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                {Health.Settings="Не удалось подтвердить остановку тестового процесса.";}
                proc.Dispose();
            }
            if (job != default) CloseHandle(job);
            gate.Release();
        }
    }
}

public partial class Board
{
    void OpenZapBenchmark(Action<string> onSelect)
    {
        if (!Engine.Admin)
        {
            Notice("Для проверки профилей Запрета запусти iZolate от имени администратора.");
            return;
        }
        if (Engine.Started)
        {
            Notice("Выключи туннель перед автоподбором профилей Запрета.");
            return;
        }
        var preflight = Engine.Inspect();
        if (!preflight.Clear)
        {
            Notice("Перед подбором профиля отключи сторонний VPN и внешний Zapret, чтобы тест проверял именно твоего провайдера:\n\n" + preflight.Summary, "Обнаружен активный конфликт");
            return;
        }
        try { ZapProfile.CheckFiles(); }
        catch (Exception ex) { Error(ex); return; }

        var w = Dialog("Подбор профиля Запрета", out var body);
        w.Width = 570;
        var desc = Note("Проверка запускает встроенный winws2 строго в изолированном диапазоне портов и проверяет доступность YouTube, видео-CDN и Discord без вмешательства в другие программы.");
        body.Children.Add(desc);

        var controls = new DockPanel { Margin = new Thickness(0, 4, 0, 10) };
        var quickBtn = Btn("Быстрая (8 основных)", () => { }, true);
        quickBtn.Margin = new Thickness(0, 0, 8, 0);
        var fullBtn = Btn("Все 24 профиля", () => { });
        fullBtn.Margin = new Thickness(0, 0, 8, 0);
        var stopBtn = Btn("Стоп", () => { });
        stopBtn.IsEnabled = false;
        Put(controls, quickBtn, Dock.Left);
        Put(controls, fullBtn, Dock.Left);
        Put(controls, stopBtn, Dock.Right);
        body.Children.Add(controls);

        var progressText = T("Выбери режим запуска проверки.", 13, "#008979", true);
        progressText.Margin = new Thickness(0, 0, 0, 10);
        body.Children.Add(progressText);

        var listStack = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = listStack,
            MaxHeight = 320,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        body.Children.Add(scroll);

        CancellationTokenSource? cts = null;
        var results = new List<ZapBenchResult>();

        void RenderResults(bool finished)
        {
            listStack.Children.Clear();
            var ranked = ZapBench.Rank(results);
            string? bestPreset = ranked.FirstOrDefault(r => r.Score > 0)?.Preset;

            foreach (var r in ranked)
            {
                bool isBest = r.Preset == bestPreset;
                string accent = r.Score == 3 ? "#008979" : r.Score > 0 ? "#AD5B1D" : "#BD407B";
                var rowBorder = new Border
                {
                    Background = B("#FFFFFF"),
                    BorderBrush = B(isBest ? "#008979" : "#DFE5EF"),
                    BorderThickness = new Thickness(isBest ? 1.6 : 1),
                    CornerRadius = new CornerRadius(11),
                    Padding = new Thickness(12, 9, 12, 9),
                    Margin = new Thickness(0, 0, 0, 7)
                };
                var row = new DockPanel();
                rowBorder.Child = row;

                var pick = Btn(isBest ? "★ Выбрать" : "Выбрать", () =>
                {
                    cts?.Cancel();
                    w.Close();
                    onSelect(r.Preset);
                }, isBest);
                pick.Padding = new Thickness(12, 6, 12, 6);
                Put(row, pick, Dock.Right);

                var badge = new Border
                {
                    Background = new SolidColorBrush(B(accent).Color) { Opacity = 0.12 },
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 3, 8, 3),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = T($"{r.Score}/3", 12, accent, true)
                };
                Put(row, badge, Dock.Left);

                string title = Path.GetFileNameWithoutExtension(r.Preset) + (isBest ? "   ·   лучший результат" : "");
                Put(row, Caption(title, r.Detail));
                listStack.Children.Add(rowBorder);
            }

            if (finished && ranked.Count > 0)
            {
                var best = ranked[0];
                progressText.Text = best.Score > 0
                    ? $"Готово! Рекомендуемый профиль: {Path.GetFileNameWithoutExtension(best.Preset)} ({best.Score}/3 · {best.AvgMs} мс)."
                    : "Ни один из проверенных профилей не получил ответ. Попробуй полную проверку (24 профиля).";
            }
        }

        async Task RunSuiteAsync(string[] presets)
        {
            cts?.Cancel();
            cts = new CancellationTokenSource();
            var ct = cts.Token;
            results.Clear();
            listStack.Children.Clear();
            quickBtn.IsEnabled = fullBtn.IsEnabled = false;
            stopBtn.IsEnabled = true;

            try
            {
                for (int i = 0; i < presets.Length; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string preset = presets[i];
                    progressText.Text = $"Проверяю [{i + 1}/{presets.Length}]: {Path.GetFileNameWithoutExtension(preset)}…";
                    var res = await ZapBench.TestPresetAsync(preset, ct);
                    results.Add(res);
                    RenderResults(finished: false);
                }
                RenderResults(finished: true);
            }
            catch (OperationCanceledException)
            {
                progressText.Text = $"Проверка остановлена ({results.Count} из {presets.Length}). Выбери любой из найденных вариантов.";
                RenderResults(finished: false);
            }
            finally
            {
                quickBtn.IsEnabled = fullBtn.IsEnabled = true;
                stopBtn.IsEnabled = false;
            }
        }

        quickBtn.Click += async (_, _) => await RunSuiteAsync(ZapBench.QuickPresets.Where(p => ZapProfile.Names.Contains(p)).ToArray());
        fullBtn.Click += async (_, _) => await RunSuiteAsync(ZapProfile.Names);
        stopBtn.Click += (_, _) => cts?.Cancel();
        w.Closed += (_, _) => cts?.Cancel();
        w.ShowDialog();
    }
}
