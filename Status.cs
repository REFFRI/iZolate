using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

static class Locations
{
    public static readonly Dictionary<string, string> Names = CultureInfo.GetCultures(CultureTypes.SpecificCultures)
        .Select(c => { try { return new RegionInfo(c.Name); } catch { return null; } })
        .Where(r => r != null && r.TwoLetterISORegionName.Length == 2).DistinctBy(r => r!.TwoLetterISORegionName)
        .ToDictionary(r => r!.TwoLetterISORegionName, r => r!.DisplayName);
    static readonly Dictionary<string, string> hints = new()
    {
        ["NL"] = "нидерланд|голланди|амстердам|amsterdam|netherlands|holland|rotterdam",
        ["DE"] = "германи|франкфурт|берлин|germany|frankfurt|berlin|deutschland|dusseldorf",
        ["FR"] = "франци|париж|france|paris",
        ["GB"] = "британи|англи|лондон|london|united kingdom|england|\\buk\\b",
        ["US"] = "сша|америк|new york|los angeles|united states|\\busa\\b",
        ["FI"] = "финлянди|хельсинки|helsinki|finland",
        ["SE"] = "швеци|стокгольм|sweden|stockholm",
        ["PL"] = "польш|варшав|warsaw|poland",
        ["RU"] = "росси|москва|moscow|russia",
        ["TR"] = "турци|стамбул|istanbul|turkey",
        ["JP"] = "япони|токио|tokyo|japan",
        ["KZ"] = "казахстан|алматы|kazakhstan",
        ["LV"] = "латви|рига|latvia|riga",
        ["CH"] = "швейцар|цюрих|zurich|switzerland",
        ["AT"] = "австри|vienna|austria",
        ["CA"] = "канад|toronto|canada",
        ["SG"] = "сингапур|singapore",
        ["EE"] = "эстони|таллин|estonia|tallinn",
        ["LT"] = "литв|вильнюс|lithuania",
        ["CZ"] = "чехи|прага|prague|czech",
        ["ES"] = "испани|madrid|spain",
        ["IT"] = "итали|милан|italy|milan",
        ["UA"] = "украин|киев|ukraine",
        ["AM"] = "армени|ереван|armenia",
        ["GE"] = "грузи|тбилиси|georgia"
    };
    public static string Guess(Network n)
    {
        var runes = n.Title.EnumerateRunes().Select(r => r.Value - 0x1f1e6).ToArray();
        for (int i = 1; i < runes.Length; i++) if (runes[i - 1] is >= 0 and < 26 && runes[i] is >= 0 and < 26)
                return new string(new[] { (char)(65 + runes[i - 1]), (char)(65 + runes[i]) });
        foreach (var pair in hints) if (Regex.IsMatch(n.Title, pair.Value, RegexOptions.IgnoreCase)) return pair.Key;
        foreach (Match m in Regex.Matches(n.Title, @"(?<![A-Za-z])([A-Z]{2})(?![A-Za-z])"))
        {
            var code = m.Groups[1].Value; if (Names.ContainsKey(code)) return code;
        }
        try
        {
            var server = JsonNode.Parse(n.Config)?["server"]?.ToString() ?? "";
            string prefix = server.Split('.')[0].ToUpperInvariant();
            var token = Regex.Match(prefix, @"^([A-Z]{2})(?:\d+|[-_]|$)").Groups[1].Value;
            if (Names.ContainsKey(token)) return token;
        }
        catch { }
        return "";
    }
}

static class ServerPing
{
    // Measure pure 1-RTT latency to the VPN server without DNS resolution overhead or multi-RTT HTTPS handshakes.
    public static async Task<int> MeasureRttAsync(string host, int port, bool isUdpOnly)
    {
        IPAddress? targetIp = null;
        if (IPAddress.TryParse(host, out var parsed)) targetIp = parsed;
        else
        {
            var addrs = await Dns.GetHostAddressesAsync(host).WaitAsync(TimeSpan.FromSeconds(2.5));
            targetIp = addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
                    ?? addrs.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetworkV6);
        }
        if (targetIp == null) return -1;

        int best = -1;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                using var ping = new Ping();
                var sw = Stopwatch.StartNew();
                var reply = await ping.SendPingAsync(targetIp, 1500).WaitAsync(TimeSpan.FromSeconds(2.0));
                sw.Stop();
                if (reply.Status == IPStatus.Success)
                {
                    int ms = reply.RoundtripTime > 0 ? (int)reply.RoundtripTime : Math.Max(1, (int)sw.ElapsedMilliseconds);
                    if (best < 0 || ms < best) best = ms;
                    if (ms < 120) break;
                }
            }
            catch { }
        }
        if (best >= 0) return best;

        if (!isUdpOnly && port > 0)
        {
            try
            {
                using var cts = new CancellationTokenSource(1800);
                using var sock = new Socket(targetIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
                var sw = Stopwatch.StartNew();
                await sock.ConnectAsync(new IPEndPoint(targetIp, port), cts.Token);
                sw.Stop();
                return Math.Max(1, (int)sw.ElapsedMilliseconds);
            }
            catch { }
        }
        return -1;
    }
}

public partial class Board
{
    readonly Dictionary<string, TextBlock> measurements = new();
    readonly Dictionary<string, string> readings = new();
    readonly Dictionary<string, string> readingTips = new();
    bool checking;
    bool checkSubscriptions=true;
    DateTime lastResume;
    void CheckOnResume()
    {
        if(sampleData || exiting || DateTime.UtcNow-lastResume<TimeSpan.FromSeconds(2))return;
        lastResume=DateTime.UtcNow;
        checkSubscriptions=true;
        if(!checking)nextCheck=DateTime.MinValue;
        UpdateHeader();
    }
    DateTime nextCheck;
    void ChooseCountry(Network n)
    {
        var w = Dialog("Страна сервера", out var box);
        box.Children.Add(Note(n.Title + "\nАвтоопределение использует название профиля и имя сервера. Адрес не отправляется в сервис геолокации."));
        var keys = Locations.Names.Keys.OrderBy(x => Locations.Names[x]).Prepend("").ToArray();
        var list = new ComboBox { ItemsSource = keys.Select(x => x == "" ? "Автоматически" : x + "   " + Locations.Names[x]), SelectedIndex = Math.Max(0, Array.IndexOf(keys, plan.Countries.GetValueOrDefault(n.Id, ""))), MaxDropDownHeight = 290 };
        box.Children.Add(list);
        var save = Btn("Сохранить", () =>
        {
            if (list.SelectedIndex > 0) plan.Countries[n.Id] = keys[list.SelectedIndex]; else plan.Countries.Remove(n.Id);
            w.Close(); Save();
        }, true); save.Margin = new Thickness(0, 15, 0, 0); box.Children.Add(save); w.ShowDialog();
    }
    FrameworkElement Badge(Network n, string color, bool editable=true)
    {
        var holder = new Border { Background = new SolidColorBrush(B(color).Color) { Opacity = .105 }, CornerRadius = new CornerRadius(10), Width = 40, Height = 40, Margin = new Thickness(0, 0, 12, 0) };
        if (n.Id != "" && n.Program == null)
        {
            string code = plan.Countries.GetValueOrDefault(n.Id) ?? Locations.Guess(n);
            if (code.Length == 2 && code.All(x => x is >= 'A' and <= 'Z'))
            {
                try
                {
                    var img = new BitmapImage(new Uri("pack://application:,,,/Flags/" + code.ToLowerInvariant() + ".png"));
                    holder.Child = new Image { Source = img, Width = 32, Height = 22, Stretch = Stretch.UniformToFill, Clip = new RectangleGeometry(new Rect(0, 0, 32, 22), 4, 4) };
                    holder.ToolTip = Locations.Names.GetValueOrDefault(code, code) + " · Нажми для выбора страны";
                }
                catch { }
            }
            holder.ToolTip ??= "Выбрать страну";
            if(editable)holder.MouseLeftButtonUp += (s, e) => { e.Handled = true; ChooseCountry(n); };
        }
        if (holder.Child == null)
        {
            var icon = T(n.Program != null ? "\uE785" : "\uE774", 19, color); icon.FontFamily = new FontFamily("Segoe MDL2 Assets"); icon.HorizontalAlignment = HorizontalAlignment.Center; holder.Child = icon;
        }
        return holder;
    }
    static bool IsVpn(Network n) => n.Id != "" && n.Program == null && !n.Kind.Contains("SOCKS", StringComparison.OrdinalIgnoreCase);
    static readonly TimeSpan PingInterval = TimeSpan.FromMinutes(2);
    StackPanel NetworkCaption(Network n)
    {
        if (n.Program != null) return Caption("Запрет 2", System.IO.Path.GetFileNameWithoutExtension(n.Program.Preset));
        var title = Regex.Replace(n.Title, @"(?:\uD83C[\uDDE6-\uDDFF]){2}", "").Trim();
        var panel = Caption(title.Length > 0 ? title : n.Title, n.Kind);
        if (IsVpn(n))
        {
            var text = (TextBlock)panel.Children[1]; measurements[n.Id] = text;
            text.Text = n.Kind + "  ·  " + readings.GetValueOrDefault(n.Id, "— мс");
            text.ToolTip = readingTips.GetValueOrDefault(n.Id, "Пинг (1 RTT) до VPN-сервера. Обновляется каждые 2 минуты; при активном туннеле дополнительно проверяется проходимость канала.");
        }
        return panel;
    }
    async Task MeasureVpn()
    {
        if (checking || sampleData || busy) return;
        var failed=new HashSet<string>();
        probes.Clear(); checking = true; nextCheck = DateTime.UtcNow + PingInterval;
        var live = Engine.Live;
        var nets = plan.Nets.Where(IsVpn).ToArray();
        using var limit = new SemaphoreSlim(5);
        try
        {
            await Task.WhenAll(nets.Select(async n =>
            {
                await limit.WaitAsync();
                try
                {
                    if (Engine.Live != live || !measurements.ContainsKey(n.Id)) return;
                    string value = "нет ответа";
                    string detailTip = "Сервер не ответил на проверку.";
                    try
                    {
                        var cfgNode = JsonNode.Parse(n.Config);
                        var server = cfgNode?["server"]?.ToString() ?? "";
                        int port = cfgNode?["server_port"]?.GetValue<int>() ?? 443;
                        string proto = cfgNode?["type"]?.ToString() ?? "";
                        bool udpProto = proto.StartsWith("hysteria", StringComparison.OrdinalIgnoreCase);

                        if (live != null)
                        {
                            int tunnelMs = -1;
                            try { tunnelMs = await live.Delay(n.Id, "https://cp.cloudflare.com/generate_204"); }
                            catch { }
                            if (tunnelMs < 0) tunnelMs = await live.Delay(n.Id, "https://connectivitycheck.gstatic.com/generate_204");
                            if (tunnelMs >= 0)
                            {
                                probes[n.Id]=tunnelMs;
                                int rtt = -1;
                                try { rtt = await ServerPing.MeasureRttAsync(server, port, udpProto); } catch { }
                                int shown = rtt > 0 ? rtt : tunnelMs;
                                value = shown + " мс";
                                detailTip = rtt > 0
                                    ? $"Пинг до сервера (1 RTT): {rtt} мс · Полный HTTPS-запрос через туннель: {tunnelMs} мс"
                                    : $"Отклик HTTPS через туннель: {tunnelMs} мс (ICMP скрыт сервером)";
                            }
                        }
                        else if (!string.IsNullOrEmpty(server))
                        {
                            int rtt = await ServerPing.MeasureRttAsync(server, port, udpProto);
                            if (rtt >= 0)
                            {
                                value = rtt + " мс";
                                detailTip = $"Пинг до сервера (1 RTT): {rtt} мс";
                            }
                        }
                    }
                    catch { }
                    if (Engine.Live != live || !measurements.ContainsKey(n.Id)) return;
                    if(!plan.Nets.Contains(n))return;
                    if(value=="нет ответа")failed.Add(n.Id);
                    readings[n.Id] = value;
                    readingTips[n.Id] = detailTip;
                    if (measurements.TryGetValue(n.Id, out var text))
                    {
                        text.Text = n.Kind + "  ·  " + value;
                        text.ToolTip = detailTip;
                    }
                }
                finally { limit.Release(); }
            }));
            if (live!=null && Engine.Live==live) await ApplyPool(live);
            if(checkSubscriptions && Engine.Live==live && !exiting)
            {
                if(busy || openDialogs>0 || dragId!=null)nextCheck=DateTime.UtcNow.AddSeconds(5);
                else
                {
                    checkSubscriptions=false;
                    var subs=FailedSubscriptions(plan,failed,DateTime.UtcNow);
                    if(subs.Count>0)await AutoRefresh(subs);
                }
            }

        }
        finally { checking = false; UpdateHeader(); }
    }
    bool wasRunning;
    void UpdateHeader()
    {
        bool enabled = Engine.Running;
        if (!sampleData && wasRunning != enabled)
        {
            MeterLayout(); downRate.Text="↓  —"; upRate.Text="↑  —"; wasRunning = enabled; failures.Clear(); now=null; monitored=null;  nextCheck = DateTime.MinValue; readings.Clear(); readingTips.Clear();
            foreach (var n in plan.Nets) if (measurements.TryGetValue(n.Id, out var t)) t.Text = n.Kind + "  ·  — мс";
        }
        status.Text = busy && !enabled ? "Подготовка…" : enabled ? "●  Включено" : "○  Выключено";
        status.Foreground = B(enabled ? "#008979" : "#63748A");
        if (tray != null) tray.Text = "iZolate · " + status.Text;
        if (!sampleData && !busy && !checking && measurements.Count > 0 && DateTime.UtcNow >= nextCheck) _ = MeasureVpn();
    }
}
