using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Net.NetworkInformation;
using System.Diagnostics;
using System.Security.Principal;
using System.Threading.Tasks;
static partial class Engine
{
    public static bool Admin => new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator);
    static Process? core;
    public static Switchboard? Live { get; private set; }
    static IntPtr job;
    public static bool Running => core is { HasExited: false };
    public static bool Started => core != null;
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr CreateJobObject(IntPtr a, string? n);
    [DllImport("kernel32")] static extern bool SetInformationJobObject(IntPtr h, int cls, byte[] buf, int size);
    [DllImport("kernel32")] static extern bool AssignProcessToJobObject(IntPtr h, IntPtr p);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    static Process Spawn(string exe, params string[] args)
    {
        Recovery.Verify(exe);
        if(exe=="sing-box.exe")Recovery.Verify("libcronet.dll");
        var si = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, exe)) { WorkingDirectory = AppContext.BaseDirectory, UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false), RedirectStandardError = true, RedirectStandardOutput = true };
        si.Environment.Remove("IZOLATE_PROCESS_POLICY");
        if(exe=="sing-box.exe" && args.FirstOrDefault()=="run" && Live!=null)
            si.Environment["IZOLATE_PROCESS_POLICY"]=Live.PolicyPath;
        foreach (var arg in args) si.ArgumentList.Add(arg);
        return Process.Start(si)!;
    }
    public static void Check(string config, bool debug = false)
    {
        using var p = Spawn("sing-box.exe", "check", "-c", "stdin");
        var err = p.StandardError.ReadToEndAsync(); p.BeginOutputReadLine();
        p.StandardInput.Write(config); p.StandardInput.Close();
        if (!p.WaitForExit(12000)) { p.Kill(); throw new InvalidOperationException("Превышено время проверки."); }
        if (p.ExitCode != 0) throw new InvalidOperationException(debug ? err.Result : "sing-box отклонил конфигурацию. Проверь параметры профиля.");
    }
    public static void Guard(string mode, params string[] files)
    {
        if (!Admin) throw new InvalidOperationException("Запусти iZolate от имени администратора.");
        using var p = Spawn("Guard.exe", new[] { mode }.Concat(files).ToArray());
        if (!p.WaitForExit(10000)) { p.Kill(); throw new InvalidOperationException("Тайм-аут WFP. Проверь блокировки."); }
        if (p.ExitCode != 0) throw new InvalidOperationException("Не удалось обновить блокировки. " + p.StandardError.ReadToEnd());
    }
    static bool Adapter() => NetworkInterface.GetAllNetworkInterfaces().Any(a => a.Name == "iZolate" && a.OperationalStatus == OperationalStatus.Up);
    public static async Task Start(Plan plan)
    {
        if (!Admin) throw new InvalidOperationException("Закрой iZolate и запусти от имени администратора.");
        if (Adapter()) throw new InvalidOperationException("Адаптер iZolate уже занят.");
        foreach (var path in plan.Routes.Keys) if (!File.Exists(path)) throw new InvalidOperationException("Обнови путь к " + Path.GetFileName(path));

        if (plan.AutoChildren) plan.Children = Families.Resolve(plan, await Task.Run(Families.Scan));
        var live = new Switchboard(plan, Desktop.Scan(false).Select(r => r.Path).Where(path => !plan.Children.ContainsKey(path)));
        string config;
        try { config = live.Build(plan, true, NoDirectIPv6()).ToJsonString(); Check(config); Inspect().RequireClear(); Guard("lock", plan.Locked); }
        catch { live.Dispose(); throw; }
        Live = live;
        var locked = plan.Locked;

        try
        {
            job = CreateJobObject(default, null); var info = new byte[144]; BitConverter.GetBytes(0x2000).CopyTo(info, 16);
            if (job == IntPtr.Zero || !SetInformationJobObject(job, 9, info, info.Length)) throw new InvalidOperationException("Не удалось настроить остановку ядра.");
            await PrepareZap(plan.Nets.FirstOrDefault(x => x.Program != null && plan.Routes.Values.Any(l => l.Id == x.Id)));
            core = Spawn("sing-box.exe", "run", "-c", "stdin");
            if (ZapActive) live.Gate!.Enable(core.Id); else if (ZapLost) throw new InvalidOperationException("Zapret 2 завершился.");
            core.BeginOutputReadLine(); core.BeginErrorReadLine();
            if (!AssignProcessToJobObject(job, core.Handle)) throw new InvalidOperationException("Не удалось привязать ядро к приложению.");
            await core.StandardInput.WriteAsync(config); core.StandardInput.Close();
            for (int i = 0; i < 60 && Running; i++)
            {
                await Task.Delay(200);
                if (Adapter() && Running)
                {
                    var path=plan.Routes.Keys.FirstOrDefault();
                    try
                    {
                        if(path==null)await live.Connections();
                        else if(await live.Current(path)!=plan.Routes[path].Id)continue;
                    } catch (System.Net.Http.HttpRequestException) { continue; } catch (TaskCanceledException) { if (i > 5) throw; continue; }
                    if (locked.Length > 0) Guard("live", locked); return;
                }
            }
            throw new InvalidOperationException("TUN не запустился. Проверь отсутствие другого VPN.");
        }
        catch { Stop(plan); throw; }
    }
    static bool NoDirectIPv6()
    {
        try
        {
            var interfaces=NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up &&
                n.NetworkInterfaceType!=NetworkInterfaceType.Loopback && !n.Name.Equals("iZolate",StringComparison.OrdinalIgnoreCase));
            return !interfaces.Any(n=>n.GetIPProperties().GatewayAddresses.Any(g=>
                g.Address.AddressFamily==System.Net.Sockets.AddressFamily.InterNetworkV6 && !g.Address.Equals(System.Net.IPAddress.IPv6None)));
        }
        catch(NetworkInformationException){return false;}
    }
    public static void Stop(Plan plan)
    {
        try { if (core != null && plan.Locked.Length > 0) Guard("lock", plan.Locked); }
        finally
        {
            Live?.Gate?.Disable();
            if (job != default) { CloseHandle(job); job = default; }
            if (Running && !core!.WaitForExit(2000)) core.Kill();
            StopZap(); core?.Dispose(); core = null; Live?.Dispose(); Live = null;
        }
    }
}


