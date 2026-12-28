using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using J = System.Text.Json.Nodes.JsonObject;

sealed record Network(string Id, string Title, string Kind, string Config, ZapProfile? Program = null, string? SubId = null);
sealed record SubscriptionItem(string Id, string Url, string Title, string UpdatedAt = "");
sealed record RecentApp(string Path, string Title, long SeenUnix);
sealed record Link(string Id, bool Locked);
sealed class Plan
{
    public bool AutoUpdate { get; set; } = true;
    public int UpdateSettingsVersion { get; set; }
    public bool RejectUnknown { get; set; }
    public List<string> Pool { get; set; } = new();
    public HashSet<string> Automatic { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool AutoChildren { get; set; } = true;
    public bool ShowHistory { get; set; }
    public List<SubscriptionItem> Subscriptions { get; set; } = new();
    public Dictionary<string, RecentApp> AppHistory { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    // Runtime only. A recycled PID must not inherit the previous process's route.
    internal Dictionary<ProcInfo,string> LastOwners = new();
    public Dictionary<string, string> Children { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Separate { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> HiddenApps { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> MutedPrompts { get; set; } = new();
    public HashSet<string> Offline { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SiteRule> Sites { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Countries { get; set; } = new();
    public bool Dark { get; set; } = true;
    public bool ThemeSelected { get; set; }
    public bool Animate { get; set; } = true;
    public List<Network> Nets { get; set; } = new();
    public Dictionary<string, Link> Routes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "iZolate-" + Updater.CurrentVersion);
    static string FileName => Path.Combine(Folder, "plan.dat");
    static Plan ReadProtected(string path)
    {
        byte[] plain = Vault.Transform(File.ReadAllBytes(path),false);
        try {return JsonSerializer.Deserialize<Plan>(plain) ?? throw new JsonException("Пустые настройки.");}
        finally {CryptographicOperations.ZeroMemory(plain);}
    }
    public static Plan Load() => ReadSnapshot(Path.GetDirectoryName(Folder)!);
    internal static Plan ReadSnapshot(string home)
    {
        var source = SelectProfile(home);
        if (source == null) return new();
        var p = ReadProtected(source);
        p.Pool ??= new();
        p.Automatic = new(p.Automatic ?? new(), StringComparer.OrdinalIgnoreCase);
        if (p.UpdateSettingsVersion==0) p.AutoUpdate=true;
        if (!p.ThemeSelected) p.Dark = true;
        p.HiddenApps = new(p.HiddenApps, StringComparer.OrdinalIgnoreCase);
        p.AppHistory = new(p.AppHistory ?? new(), StringComparer.OrdinalIgnoreCase);
        p.Subscriptions ??= new();
        p.Children = new(p.Children, StringComparer.OrdinalIgnoreCase);
        p.Separate = new(p.Separate, StringComparer.OrdinalIgnoreCase);
        p.Offline = new(p.Offline, StringComparer.OrdinalIgnoreCase);
        p.Sites = new(p.Sites, StringComparer.OrdinalIgnoreCase);
        p.Routes = new(p.Routes, StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < p.Nets.Count; i++)
        {
            var n = p.Nets[i];
            if (n.Program != null)
            {
                var name = Path.GetFileName(n.Program.Preset);
                if (!ZapProfile.Names.Contains(name)) name = "general.bat";
                p.Nets[i] = ZapProfile.Read(name) with { Id = n.Id };
            }
            else if (n.Kind.StartsWith("Zapret",StringComparison.Ordinal)) p.Nets[i] = n with { Kind = "SOCKS · внешний", Title = "Локальный SOCKS" };
        }
        if (Path.GetFileName(Path.GetDirectoryName(source)) == "iZolate-2.3.4")
            Migrate234(p,Path.Combine(home,"iZolate-2.3","plan.dat"));
        var current = Path.Combine(home,"iZolate-"+Updater.CurrentVersion,"plan.dat");
        if (!string.Equals(source,current,StringComparison.OrdinalIgnoreCase)) p.SaveTo(current);
        return p;
    }
    internal static string? SelectProfile(string home)
    {
        string[] names = {"iZolate-"+Updater.CurrentVersion,"iZolate-2.3.7","iZolate-2.3.6","iZolate-2.3.5",
            "iZolate-2.3.4","iZolate-2.3","iZolate","iZolato"};
        return names.Select(name=>Path.Combine(home,name,"plan.dat")).FirstOrDefault(File.Exists);
    }

    // Only the original 2.3.4 migration is eligible. Later explicit routes always win.
    static void Migrate234(Plan p,string previous)
    {
        if (File.Exists(previous))
        {
            string listen = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),"Listen.exe");
            if (File.Exists(listen) && p.Separate.Contains(listen) && p.AutoChildren && !p.Offline.Contains(listen) &&
                !p.Routes.ContainsKey(listen) && !p.Sites.ContainsKey(listen))
            {
                try
                {
                    var before = ReadProtected(previous);
                    var saved = before?.Routes.FirstOrDefault(x=>StringComparer.OrdinalIgnoreCase.Equals(x.Key,listen)).Value;
                    if (saved is { Locked:false } && p.Nets.Any(n=>n.Id==saved.Id && n.Kind=="Hysteria 2"))
                    {
                        p.Routes[listen]=saved;
                        p.Separate.Remove(listen);
                        p.HiddenApps.Remove(listen);
                        Health.Settings="При переносе из 2.3.4 восстановлено старое правило Listen.";
                    }
                }
                catch(Exception e) when (e is IOException or CryptographicException or JsonException or UnauthorizedAccessException) { Health.Settings="Не удалось прочитать старое правило Listen."; }
            }
        }
    }
    public void Save() => SaveTo(FileName);
    internal void SaveTo(string file)
    {
        UpdateSettingsVersion=1;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(this);
        try { File.WriteAllBytes(tmp, Vault.Transform(plain, true)); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        if (File.Exists(file)) File.Replace(tmp, file, file + ".bak");
        else File.Move(tmp, file);
    }
    public string[] Locked => Routes.Where(x => x.Value.Locked).Select(x => x.Key).ToArray();
    public string Make(ZapGate? gate = null)
    {
        var outs = new JsonArray(new J { ["type"] = "direct", ["tag"] = "direct" });
        var rules = new JsonArray();
        foreach (var g in Routes.GroupBy(x => x.Value.Id))
        {
            var n = Nets.Single(n => n.Id == g.Key);
            var o = n.Program == null ? JsonNode.Parse(n.Config)!.AsObject() : gate?.Outbound() ?? throw new InvalidOperationException("Нужен изолированный прокси."); o["tag"] = n.Id; outs.Add(o);
            rules.Add(new J { ["process_path"] = JsonSerializer.SerializeToNode(g.Select(x => x.Key)), ["action"] = "route", ["outbound"] = n.Id });
        }
        var tun = new J { ["type"] = "tun", ["interface_name"] = "iZolate", ["address"] = new JsonArray("172.29.254.1/30", "fdfe:1234:9876::1/126"), ["auto_route"] = true, ["dns_mode"] = "disabled", ["stack"] = "mixed", ["mtu"] = 1400 };
        return new J
        {
            ["log"] = new J { ["level"] = "error" },
            ["inbounds"] = new JsonArray(tun),
            ["outbounds"] = outs,
            ["route"] = new J { ["auto_detect_interface"] = true, ["rules"] = rules, ["final"] = "direct" }
        }.ToJsonString();
    }
}
static class Vault
{
    [StructLayout(LayoutKind.Sequential)] struct Blob { public int n; public IntPtr p; }
    [DllImport("crypt32", SetLastError = true)] static extern bool CryptProtectData(ref Blob b, IntPtr d, IntPtr e, IntPtr r, IntPtr p, int f, out Blob o);
    [DllImport("crypt32", SetLastError = true)] static extern bool CryptUnprotectData(ref Blob b, IntPtr d, IntPtr e, IntPtr r, IntPtr p, int f, out Blob o);
    [DllImport("kernel32")] static extern IntPtr LocalFree(IntPtr p);
    public static byte[] Transform(byte[] data, bool protect)
    {
        var h = GCHandle.Alloc(data, GCHandleType.Pinned); Blob output = default;
        try
        {
            var b = new Blob { p = h.AddrOfPinnedObject(), n = data.Length };
            if (!(protect ? CryptProtectData(ref b, default, default, default, default, 1, out output) : CryptUnprotectData(ref b, default, default, default, default, 1, out output))) throw new CryptographicException("Не удалось открыть хранилище Windows.");
            var a = new byte[output.n]; Marshal.Copy(output.p, a, 0, a.Length); return a;
        }
        finally { h.Free(); LocalFree(output.p); }
    }
}
static partial class Profiles
{
    static string Dec(string s) => Uri.UnescapeDataString(s);
    static string Decode(string s) { s = s.Replace('-', '+').Replace('_', '/'); return Encoding.UTF8.GetString(Convert.FromBase64String(s.PadRight((s.Length + 3) / 4 * 4, '='))); }
    public static List<Network> Parse(string data, string name, bool zap)
    {
        data = data.Trim();
        if (zap && !data.Contains("://")) data = "socks5://" + data;
        if (!data.Contains("://")) data = Decode(string.Concat(data.Where(c => !char.IsWhiteSpace(c))));
        var lines = data.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var result = new List<Network>();
        foreach (var line in lines)
        {
            if (line.StartsWith('#')) continue;
            if (!Uri.TryCreate(line, UriKind.Absolute, out var u) || u.Host == "") throw new FormatException("Неверная ссылка профиля.");
            var q = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var x in u.Query.TrimStart('?').Split('&')) { var pair = x.Split('=', 2); if (pair.Length == 2) q[Dec(pair[0])] = Dec(pair[1]); }
            string Get(string k, string d = "") => q.GetValueOrDefault(k, d);
            string Need(string s) => string.IsNullOrEmpty(s) ? throw new FormatException("Не хватает параметров профиля.") : s;
            string type = u.Scheme switch { "hy2" => "hysteria2", "socks5" => "socks", "socks4" => "socks", _ => u.Scheme };
            if (zap && (type != "socks" || !u.IsLoopback)) throw new FormatException("Для Zapret нужен локальный SOCKS, например 127.0.0.1:1080.");
            if (Get("insecure") == "1" || Get("allowInsecure") == "1" || Get("insecure") == "true") throw new FormatException("Проверку сертификата отключать нельзя.");
            if (u.AbsolutePath is not ("" or "/") || Get("mport") != "" || Get("pinSHA256") != "") throw new FormatException("Путь, диапазон портов или pin в ссылке не поддерживается.");
            var pass = Dec(u.UserInfo);
            var o = new J { ["type"] = type, ["server"] = u.IdnHost, ["server_port"] = u.Port < 1 ? 443 : u.Port };
            switch (type)
            {
                case "hysteria2":
                    o["password"] = Need(pass);
                    if (Get("obfs") != "") { if (Get("obfs") != "salamander") throw new FormatException("Только Salamander."); o["obfs"] = new J { ["type"] = "salamander", ["password"] = Need(Get("obfs-password")) }; }
                    break;
                case "hysteria":
                    o["auth_str"] = Need(Get("auth", pass)); o["up_mbps"] = int.Parse(Get("upmbps", "10"),System.Globalization.CultureInfo.InvariantCulture); o["down_mbps"] = int.Parse(Get("downmbps", "50"),System.Globalization.CultureInfo.InvariantCulture);
                    if (Get("obfs") != "") o["obfs"] = Get("obfs"); break;
                case "socks":
                    if (u.Port <= 0) throw new FormatException("Укажи порт SOCKS.");
                    o["version"] = u.Scheme == "socks4" ? "4" : "5";
                    if (pass != "") { var a = u.UserInfo.Split(':', 2); o["username"] = Dec(a[0]); if (a.Length > 1) o["password"] = Dec(a[1]); }
                    break;
                case "vless":
                    o["uuid"] = Guid.Parse(pass).ToString(); if (Get("flow") != "") o["flow"] = Get("flow"); break;
                case "trojan": o["password"] = Need(pass); break;
                default: throw new FormatException("Поддерживаются ссылки Hysteria, HY2, VLESS, Trojan и SOCKS.");
            }
            if (type != "socks")
            {
                var sec = Get("security", "tls");
                if (sec != "tls" && sec != "reality") throw new FormatException("Нужен TLS или Reality.");
                var tls = new J { ["enabled"] = true, ["server_name"] = Get("sni", Get("peer", u.IdnHost)) };
                if (Get("alpn") != "") tls["alpn"] = JsonSerializer.SerializeToNode(Get("alpn").Split(','));
                if (sec == "reality" || Get("fp") != "") tls["utls"] = new J { ["enabled"] = true, ["fingerprint"] = Get("fp", "chrome") };
                if (sec == "reality") tls["reality"] = new J { ["enabled"] = true, ["public_key"] = Need(Get("pbk")), ["short_id"] = Get("sid") };
                o["tls"] = tls;
                switch (Get("type", "tcp"))
                {
                    case "tcp": case "raw": break;
                    case "ws": o["transport"] = new J { ["type"] = "ws", ["path"] = Get("path", "/"), ["headers"] = new J { ["Host"] = Get("host", u.IdnHost) } }; break;
                    case "grpc": o["transport"] = new J { ["type"] = "grpc", ["service_name"] = Get("serviceName") }; break;
                    default: throw new FormatException("Неизвестный транспорт.");
                }
            }
            string label = name != "" && lines.Length == 1 ? name : u.Fragment.Length > 1 ? Dec(u.Fragment[1..]) : zap ? "Zapret" : u.IdnHost;
            result.Add(new("n" + Guid.NewGuid().ToString("N"), label, zap ? "Zapret · SOCKS" : type == "hysteria2" ? "Hysteria 2" : type, o.ToJsonString()));
        }
        if (result.Count == 0) throw new FormatException("Пустой профиль."); return result;
    }
}
