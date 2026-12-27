using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Net.NetworkInformation;
using Microsoft.Win32;

sealed class Preflight
{
    readonly HashSet<string> issues = new(StringComparer.OrdinalIgnoreCase);
    readonly List<string> notices = new();
    bool radminRoute;
    public bool Clear => issues.Count == 0;
    public string Summary => (Clear ? "Явных конфликтов не найдено." : string.Join("\n", issues.Select(x => "• " + x))) + (notices.Count == 0 ? "" : "\n\n" + string.Join("\n", notices));
    public void RequireClear()
    {
        if (!Clear) throw new InvalidOperationException("Подключение отменено.\n\n" + Summary + "\n\nПроверь указанные подключения и повтори проверку. iZolate не отключает чужие программы.");
    }
    public void Service(int flags)
    {
        radminRoute = (flags & 16) != 0;
        if ((flags & 32) != 0) issues.Add("Не удалось определить активный маршрут Windows.");
        if ((flags & 1) != 0) issues.Add("Активна служба Zapret или winws.");
        if ((flags & 2) != 0) issues.Add("Запущена служба туннеля WireGuard или AmneziaWG.");
        if ((flags & 4) != 0) issues.Add("Подключён VPN Windows.");
        if ((flags & 8) != 0 || flags < 0 || flags > 63) issues.Add("Не удалось проверить службы и VPN Windows.");
    }
    public void ProcessName(string name, int pid, int ownCore, int ownZap)
    {
        if (pid == ownCore || pid == ownZap) return;
        if (Regex.IsMatch(name, @"^(?:winws2?|nfqws2?|zapret2?|goodbyedpi)(?:$|[-_. (])", RegexOptions.IgnoreCase))
            issues.Add($"Найден внешний процесс {name}.exe (PID {pid}).");
        if (Regex.IsMatch(name, @"^(sing-box|sing-box-client|openvpn|openvpn3|hiddifycli|mihomo|clash-meta|xray)$", RegexOptions.IgnoreCase))
            issues.Add($"Запущено другое сетевое ядро {name}.exe (PID {pid}).");
    }
    public void Adapter(string alias, string description, NetworkInterfaceType type, bool up, bool ownTunnel)
    {
        if (!up || type == NetworkInterfaceType.Loopback || ownTunnel && alias.Equals("iZolate", StringComparison.OrdinalIgnoreCase)) return;
        if (description.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(description, "Teredo|ISATAP|6to4", RegexOptions.IgnoreCase)) return;
        if (description.Contains("Radmin VPN", StringComparison.OrdinalIgnoreCase) && !radminRoute)
        {
            notices.Add("Radmin VPN активен. Windows выбрала другие маршруты для проверенных адресов."); return;
        }
        if (type == NetworkInterfaceType.Ppp || type == NetworkInterfaceType.Tunnel ||
           Regex.IsMatch(alias + " " + description, @"iZolat[eo]|vpn|wintun|wireguard|amnezia|hiddify|sing-box|tailscale|zerotier|cloudflare warp|nordlynx|tap-windows|openconnect|tun2socks|mihomo|clash|v2ray|outline|fortinet|anyconnect|(?:^|\W)(tun|tap)\d*(?:\W|$)", RegexOptions.IgnoreCase))
            issues.Add("Возможный активный туннель — " + alias + " (" + description + ").");
    }
    public void Proxy(bool enabled, bool pac)
    {
        if (enabled) issues.Add("В Windows включён системный прокси.");
        if (pac) issues.Add("В Windows задан сценарий настройки прокси (PAC).");
    }
    public static Preflight Inspect(int ownCore = 0, int ownZap = 0)
    {
        var report = new Preflight();
        try
        {
            Recovery.Verify("Probe.exe");
            using var tool = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "Probe.exe")) { UseShellExecute = false, CreateNoWindow = true })!;
            if (tool.WaitForExit(3500)) report.Service(tool.ExitCode);
            else { tool.Kill(); report.Service(8); }
        }
        catch { report.Service(8); }
        try
        {
            foreach (var p in Process.GetProcesses()) using (p)
                {
                    try { report.ProcessName(p.ProcessName, p.Id, ownCore, ownZap); } catch (InvalidOperationException) { }
                }
        }
        catch { report.issues.Add("Не удалось проверить запущенные процессы."); }
        try
        {
            var adapters = NetworkInterface.GetAllNetworkInterfaces();
            if (adapters.Length == 0) report.issues.Add("Windows не вернула список сетевых адаптеров.");
            foreach (var a in adapters) report.Adapter(a.Name, a.Description, a.NetworkInterfaceType, a.OperationalStatus == OperationalStatus.Up, ownCore != 0);
        }
        catch { report.issues.Add("Не удалось проверить активные сетевые адаптеры."); }
        try
        {
            const string sub = @"Software\Microsoft\Windows\CurrentVersion\Internet Settings";
            using var policy = Registry.LocalMachine.OpenSubKey(@"Software\Policies\Microsoft\Windows\CurrentVersion\Internet Settings");
            var root = policy?.GetValue("ProxySettingsPerUser") is 0 ? Registry.LocalMachine : Registry.CurrentUser;
            using var settings = root.OpenSubKey(sub);
            if (settings == null) report.issues.Add("Не удалось прочитать параметры прокси Windows.");
            else report.Proxy(settings.GetValue("ProxyEnable") is 1, !string.IsNullOrWhiteSpace(settings.GetValue("AutoConfigURL") as string));
        }
        catch { report.issues.Add("Не удалось проверить прокси Windows."); }
        return report;
    }
    public static void Test()
    {
        var r = new Preflight();
        r.Adapter("Teredo", "Microsoft Teredo Tunneling Adapter", NetworkInterfaceType.Tunnel, true, false);
        r.Adapter("Radmin VPN", "Famatech Radmin VPN Ethernet Adapter", NetworkInterfaceType.Ethernet, true, false);
        r.Adapter("Ethernet", "Intel Ethernet", NetworkInterfaceType.Ethernet, true, false);
        r.Adapter("Hiddify", "Wintun", NetworkInterfaceType.Ethernet, false, false);
        r.Adapter("iZolate", "Wintun", NetworkInterfaceType.Ethernet, true, true);
        r.ProcessName("sing-box", 42, 42, 0); r.ProcessName("winws2", 23, 42, 23);
        r.ProcessName("Hiddify", 51, 42, 23); r.RequireClear();
        Action<Preflight>[] conflicts ={x=>x.Service(32),x=>{x.Service(16);x.Adapter("Radmin VPN","Radmin VPN Ethernet Adapter",NetworkInterfaceType.Ethernet,true,false);},x=>x.Service(1),x=>x.Service(2),x=>x.Service(4),x=>x.Service(8),
          x=>x.Proxy(true,false),x=>x.Proxy(false,true),x=>x.ProcessName("winws",22,0,0),x=>x.ProcessName("WINWS2",55,0,23),
          x=>x.ProcessName("sing-box",44,42,0),x=>x.Adapter("vpn","Wintun",NetworkInterfaceType.Ethernet,true,false),
          x=>x.Adapter("iZolate","Wintun",NetworkInterfaceType.Ethernet,true,false)};
        foreach (var f in conflicts) { r = new(); f(r); if (r.Clear) throw new Exception("Preflight missed a conflict"); }
    }
}
static partial class Engine
{
    public static Preflight Inspect() => Preflight.Inspect(Running ? core!.Id : 0, ZapActive ? zap!.Id : 0);
}
