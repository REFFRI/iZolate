using System;
using System.IO;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;

static class UpdateSwap
{
    internal const string Prefix = ".izolate-update-";
    const string Exe = "iZolate.exe";
    static string Event(string id,string phase) => @"Local\iZolate-" + id + phase;
    internal static string InstallRoot()
    {
        var app = new DirectoryInfo(AppContext.BaseDirectory);
        if (!app.Name.Equals("App",StringComparison.OrdinalIgnoreCase) || app.Parent == null ||
            !File.Exists(Path.Combine(app.Parent.FullName,Exe)) || app.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new InvalidOperationException("Для обновления распакуй полную версию рядом с папкой App.");
        return app.Parent.FullName;
    }
    static string Id(string dir)
    {
        var name = Path.GetFileName(dir);
        if (!name.StartsWith(Prefix,StringComparison.Ordinal) || !Guid.TryParseExact(name[Prefix.Length..],"N",out _))
            throw new InvalidDataException("Неверная папка подготовки.");
        return name[Prefix.Length..];
    }
    internal static void Discard(string dir)
    {
        try
        {
            _ = Id(dir);
            if (Directory.Exists(dir) && !File.GetAttributes(dir).HasFlag(FileAttributes.ReparsePoint))
                Directory.Delete(dir,true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Health.Update="Не удалось убрать временный пакет."; }
    }
    internal static void Validate(string root,string expected)
    {
        var app=Path.Combine(root,"App");
        foreach(var name in new[]{Exe,"iZolate.dll","iZolate.runtimeconfig.json","iZolate.deps.json",
            "Guard.exe","Probe.exe","libcronet.dll","sing-box.exe","coreclr.dll","Flowseal/bin/winws2.exe"})
            if(!File.Exists(Path.Combine(app,name))) throw new InvalidDataException("Неполный пакет приложения.");
        var version=AssemblyName.GetAssemblyName(Path.Combine(app,"iZolate.dll")).Version;
        if(!File.Exists(Path.Combine(root,Exe)) || version?.ToString(3)!=expected)
            throw new InvalidDataException("Версия приложения не соответствует подписи.");
    }

    static Process Run(string root,params string[] args)
    {
        var app=Path.Combine(root,"App");
        var si=new ProcessStartInfo(Path.Combine(app,Exe)){WorkingDirectory=app,UseShellExecute=false};
        foreach(var arg in args) si.ArgumentList.Add(arg);
        return Process.Start(si) ?? throw new IOException("Не удалось запустить iZolate.");
    }

    // The verified new runtime prepares a second, clean installation beside the old one.
    // The running client remains intact until both stages have passed verification.
    internal static async Task Launch(string dir,Action stop,CancellationToken cancel)
    {
        var id=Id(dir);
        using var prepared=new EventWaitHandle(false,EventResetMode.AutoReset,Event(id,"-prepared"));
        using var commit=new EventWaitHandle(false,EventResetMode.AutoReset,Event(id,"-commit"));
        using var worker=Run(Path.Combine(dir,"runner"),"--install-signed",Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        var watch=Stopwatch.StartNew();
        while(!prepared.WaitOne(0))
        {
            if(worker.HasExited || watch.Elapsed.TotalSeconds>90)
                throw new IOException("Проверка обновления не завершена. Рабочая версия сохранена.");
            await Task.Delay(100,cancel);
        }
        cancel.ThrowIfCancellationRequested();
        stop();
        commit.Set();
    }

    internal static void Swap(string root,string next,string backup,Action check)
    {
        string app=Path.Combine(root,"App"), launcher=Path.Combine(root,Exe);
        string previous=Path.Combine(backup,"App"), previousExe=Path.Combine(backup,Exe);
        string fresh=Path.Combine(next,"App"), freshExe=Path.Combine(next,Exe);
        if(Directory.Exists(backup))throw new IOException("Папка копии уже существует.");
        Directory.CreateDirectory(backup);
        bool moved=false, saved=false, installed=false, replaced=false;
        try
        {
            Directory.Move(app,previous); moved=true;
            File.Move(launcher,previousExe); saved=true;
            Directory.Move(fresh,app); installed=true;
            File.Move(freshExe,launcher); replaced=true;
            check();
        }
        catch
        {
            if(replaced) File.Move(launcher,freshExe);
            if(installed) Directory.Move(app,fresh);
            if(saved) File.Move(previousExe,launcher);
            if(moved) Directory.Move(previous,app);
            throw;
        }
    }

    internal static int Install(int parentId)
    {
        if(!Engine.Admin) return 2;
        bool committed=false;
        string? root=null;
        try
        {
            var runner=new DirectoryInfo(InstallRoot());
            var dir=runner.Parent!;
            if(runner.Name!="runner" || dir.Attributes.HasFlag(FileAttributes.ReparsePoint))return 2;
            var id=Id(dir.FullName);
            root=dir.Parent!.FullName;
            using var parent=Process.GetProcessById(parentId);
            string current=Path.Combine(root,"App",Exe);
            if (!string.Equals(parent.MainModule?.FileName,current,StringComparison.OrdinalIgnoreCase) ||
                File.GetAttributes(Path.Combine(root,"App")).HasFlag(FileAttributes.ReparsePoint))return 2;
            using var prepared=EventWaitHandle.OpenExisting(Event(id,"-prepared"));
            using var commit=EventWaitHandle.OpenExisting(Event(id,"-commit"));
            string manifest=Path.Combine(dir.FullName,"manifest.json");
            if(new FileInfo(manifest).Length>262144)return 2;
            var release=Updater.ReadManifest(File.ReadAllText(manifest),Updater.PublicKey());
            var old=AssemblyName.GetAssemblyName(Path.Combine(root,"App","iZolate.dll")).Version!;
            if(release.Version!=Updater.CurrentVersion || !Updater.IsNewer(release.Version,old.ToString()))return 2;
            Recovery.VerifyAll();
            ZapProfile.CheckFiles();
            string next=Path.Combine(dir.FullName,"next");
            Updater.ExtractVerifiedZip(Path.Combine(dir.FullName,"package.zip"),release.FullSha256,next);
            Validate(next,release.Version);
            prepared.Set();
            if(!commit.WaitOne(TimeSpan.FromSeconds(60)) || !parent.WaitForExit(60000))return 3;
            committed=true;
            string backup=Path.Combine(root,$"iZolate-backup-{old.ToString(3)}-{id[..8]}");
            using var ready=new EventWaitHandle(false,EventResetMode.AutoReset,Event(id,"-ready"));
            Swap(root,next,backup,()=>{
                Validate(root,release.Version);
                using var child=Run(root,"--just-updated","--update-ready",id,Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
                var timer=Stopwatch.StartNew();
                while(!ready.WaitOne(100))
                {
                    if(child.HasExited)throw new IOException("Новая версия не открылась.");
                    if(timer.Elapsed.TotalSeconds>60)
                    {
                        if(!child.HasExited){child.Kill();child.WaitForExit(10000);}
                        throw new TimeoutException("Тайм-аут запуска.");
                    }
                }
            });
            return 0;
        }
        catch (Exception)
        {
            if (committed && root!=null)
            {
                MessageBox.Show("Не удалось подтвердить запуск новой версии. Проверь предыдущую сборку и папку iZolate-backup рядом с App.","iZolate");
                try {if(File.Exists(Path.Combine(root,"App",Exe)))using(Run(root)){}}
                catch(Exception e) when (e is IOException or System.ComponentModel.Win32Exception){return 5;}
            }
            return 4;
        }
    }

    internal static void SignalWhenReady(Board window)
    {
        var args=Environment.GetCommandLineArgs();
        if(args.Length!=5 || args[1]!="--just-updated" || args[2]!="--update-ready" ||
            !Guid.TryParseExact(args[3],"N",out _) || !int.TryParse(args[4],out int pid))return;
        window.ContentRendered+=async (_,_)=>{
            try
            {
                var dir=Path.Combine(InstallRoot(),Prefix+args[3]);
                using var worker=Process.GetProcessById(pid);
                if (!string.Equals(worker.MainModule?.FileName,Path.Combine(dir,"runner","App",Exe),StringComparison.OrdinalIgnoreCase))return;
                using var ready=EventWaitHandle.OpenExisting(Event(args[3],"-ready"));
                ready.Set();
                await worker.WaitForExitAsync();
                if(worker.ExitCode==0)await Task.Run(()=>Discard(dir));
            }
            catch(Exception e) when (e is IOException or ArgumentException or InvalidOperationException or
                WaitHandleCannotBeOpenedException or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
            {Health.Update="Проверьте резервную копию обновления.";}
        };
    }
}
