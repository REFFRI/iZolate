using System;
using System.IO;
using System.Linq;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Text.Json;
using System.Collections.Generic;
using System.Threading.Tasks;

// Only the preset basename persists. Never run a BAT, a saved executable or saved launch arguments.
sealed record ZapProfile(string Preset)
{
    public const string Version = "2.0.0";
    static readonly string Root = Path.Combine(AppContext.BaseDirectory, "Flowseal");
    static readonly Dictionary<string, string> files = Manifest();
    static Dictionary<string, string> Manifest()
    {
        using var stream = typeof(ZapProfile).Assembly.GetManifestResourceStream("Flowseal.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }
    public static string[] Names => files.Keys.Where(x => x.EndsWith(".bat",StringComparison.Ordinal)).OrderBy(x => x != "general.bat").ThenBy(x => Regex.Replace(x, @"\d+", m => m.Value.PadLeft(4, '0'))).ToArray();
    public static string Label(string preset) => "Zapret 2 · " + Path.GetFileNameWithoutExtension(preset);
    public static Network Read(string name)
    {
        if (!Names.Contains(name)) throw new FormatException("Выбери встроенный профиль Flowseal.");
        return new("n" + Guid.NewGuid().ToString("N"), Label(name), "Flowseal " + Version, "{}", new(name));
    }
    public static void CheckFiles()
    {
        foreach (var (name, hash) in files)
        {
            var path = Path.Combine(Root, name);
            using var stream = File.OpenRead(path); using var sha = SHA256.Create();
            if (Convert.ToHexString(sha.ComputeHash(stream)) != hash)
                throw new IOException("Изменён файл Flowseal " + name + ". Восстанови папку Flowseal из архива iZolate.");
        }
    }
    public string[] Arguments(string scope)
    {
        if (!Names.Contains(Preset) || string.IsNullOrWhiteSpace(scope)) throw new InvalidOperationException("Не задан профиль или границы обработки Zapret 2.");
        string text = Regex.Replace(File.ReadAllText(Path.Combine(Root, Preset)), @"\^\s*\r?\n", " ");
        var start = Regex.Match(text, @"(?im)^\s*start\s+[^\r\n]*?winws2\.exe""?\s+(--[^\r\n]+)");
        if (!start.Success) throw new FormatException("Не найдена строка winws2.");
        // Reproduce Flowseal 2.0.0 service.bat's default YoutubeWS mode without running a batch script.
        const string youtubeOptions = @"--wf-tcp-empty=1 --ipcache-hostname=1 --lua-init=@..\lua\wssize-compensate.lua --lua-init=@..\lua\wssize-retry.lua";
        const string youtubeProfile = "--name=GooglevideoWS --filter-tcp=443 --hostlist-domains=googlevideo.com --payload=all --in-range=-s1 --lua-desync=wssize_first_retry --lua-desync=wssize_compensate --in-range=x --lua-desync=wssize:wsize=1:scale=1 --payload=tls_client_hello --lua-desync=multidisorder:pos=1,midsld-1:ip_id=zero --new";
        string args = start.Groups[1].Value.Replace("%YoutubeWSOptions%", youtubeOptions).Replace("%YoutubeWSProfile%", youtubeProfile)
           .Replace("%BIN%", @".\").Replace("%LISTS%", @"..\lists\").Replace("%LUA%", @"..\lua\")
           .Replace("%GameFilterTCP%", "12").Replace("%GameFilterUDP%", "12");
        var parts = Regex.Matches(args, @"(?:[^\s""]+|""[^""]*"")+").Select(m => m.Value.Replace("\"", "")).ToList();
        if (parts.Count < 12 || parts.Any(x => x.Contains('%') || !x.StartsWith("--",StringComparison.Ordinal) || x.StartsWith("--wf-",StringComparison.Ordinal) && x != "--wf-tcp-empty=1" && !(x.StartsWith("--wf-tcp-out=",StringComparison.Ordinal) || x.StartsWith("--wf-udp-out=",StringComparison.Ordinal))) ||
           !parts.Contains("--new") || !parts.Any(x => x.StartsWith("--lua-desync=",StringComparison.Ordinal))) throw new FormatException("Не удалось ограничить профиль Flowseal.");
        parts.Insert(0, "--wf-raw-filter=" + scope);
        return parts.ToArray();
    }
    public Process Launch(string scope)
    {
        CheckFiles();
        if (Process.GetProcessesByName("winws").Length != 0 || Process.GetProcessesByName("winws2").Length != 0)
            throw new InvalidOperationException("Обнаружен отдельный Zapret. Останови его перед использованием изолированного профиля.");
        var psi = new ProcessStartInfo(Path.Combine(Root, "bin", "winws2.exe")) { WorkingDirectory = Path.Combine(Root, "bin"), UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in Arguments(scope)) psi.ArgumentList.Add(arg);
        return Process.Start(psi) ?? throw new InvalidOperationException("Не удалось запустить Zapret 2.");
    }
}

static partial class Engine
{
    static Process? zap;
    static string? zapId;
    public static bool ZapActive => zap is { HasExited: false };
    public static string? ActiveZapId => ZapActive ? zapId : null;
    public static bool ZapLost => zap is { HasExited: true };
    public static void StopZap()
    {
        var gate = Live?.Gate;
        gate?.Disable();
        if (zap != null)
        {
            if (!zap.HasExited) { try { zap.Kill(); } catch (InvalidOperationException) { } zap.WaitForExit(); }
            zap.Dispose(); zap = null;
        }
        zapId = null;
        gate?.Release();
    }
    public static void DropUnusedZap(Plan plan)
    {
        if (zapId != null && !plan.Routes.Values.Any(l => l.Id == zapId)) StopZap();
    }
    public static async Task PrepareZap(Network? n)
    {
        if (n?.Program == null) return;
        Inspect().RequireClear();
        if (ZapActive)
        {
            if (zapId != n.Id) throw new InvalidOperationException("Сначала отсоедини все приложения от другого профиля Zapret 2.");
            return;
        }
        if (zap != null) StopZap();
        var gate = Live?.Gate ?? throw new InvalidOperationException("Локальный прокси недоступен.");
        try
        {
            var scope = gate.Reserve();
            zap = n.Program.Launch(scope); zapId = n.Id;
            if (!AssignProcessToJobObject(job, zap.Handle)) throw new InvalidOperationException("Не удалось подключить управление Zapret 2.");
            var proc = zap;
            proc.Exited += (s, e) => { if (ReferenceEquals(proc, zap)) gate.Disable(); };
            proc.EnableRaisingEvents = true;
            await Task.Delay(900);
            if (proc.HasExited) throw new InvalidOperationException("Zapret 2 не запустился. Системный режим отключён.");
            if (Running) gate.Enable(core!.Id);
        }
        catch { StopZap(); throw; }
    }
}
