using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;

internal static class ReleaseTests
{
    static void Check(bool condition, string message)
    {
        if(!condition) throw new InvalidOperationException(message);
    }

    static void Reject(Action test)
    {
        try {test();}
        catch(InvalidDataException){return;}
        throw new InvalidOperationException("Expected rejection.");
    }

    internal static void Run()
    {
        using var key=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string pub=Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
        var m=new UpdateManifest { Version="2.4.0",FullSize=100,FullSha256=new string('A',64),
            FullUrl="https://usecommunity.world/izolate/iZolate-win-x64-2.4.0.zip" };
        string Sign(bool change=false)
        {
            var bytes=JsonSerializer.SerializeToUtf8Bytes(m);
            var signature=key.SignData(bytes,HashAlgorithmName.SHA256);
            if(change) signature[0]^=1;
            return JsonSerializer.Serialize(new{signed=bytes,signature});
        }
        Check(Updater.ReadManifest(Sign(),pub).Version==m.Version,"Signed release");
        Reject(()=>Updater.ReadManifest(Sign(true),pub));
        Reject(()=>Updater.ReadManifest(Sign(),Updater.PublicKey()));
        Reject(()=>Updater.ReadManifest(JsonSerializer.Serialize(m),pub,true));
        Check(Updater.ReadManifest("{\"version\":\"2.3.7\"}",pub,true).Envelope==null,"Legacy notice");
        m.FullSize=Updater.MaxArchive+1;
        Reject(()=>Updater.ReadManifest(Sign(),pub));
        m.FullSize=100;
        m.FullUrl="https://example.org/iZolate-win-x64-2.4.0.zip";
        Reject(()=>Updater.ReadManifest(Sign(),pub));
        Check(Health.Filters("1 1 2 2 2 2 ",1,2).Contains("соответствует"),"Filter counts");
        Check(Health.Filters("1 0 2 2 2 2",1,2).Contains("отличается"),"Filter mismatch");
        var root=Directory.CreateTempSubdirectory("izolate-release-");
        try
        {
            string dir=root.FullName;
            string zip=Path.Combine(dir,"test.zip");
            using(var z=ZipFile.Open(zip,ZipArchiveMode.Create))
            {
                z.CreateEntry("iZolate.exe");
                z.CreateEntry("unexpected.txt");
            }
            Reject(()=>Updater.ExtractVerifiedZip(zip,Updater.ComputeSha256Hex(zip),Path.Combine(dir,"bad")));
            Check(!Directory.Exists(Path.Combine(dir,"bad")),"Archive must fail before extracting");
            Migrate(dir);
            Rollback(dir);
        }
        finally {root.Delete(true);}
    }

    static void Migrate(string dir)
    {
        string old=Path.Combine(dir,"iZolate-2.3.7","plan.dat");
        const string app=@"C:\Test\Listen.exe";
        var plan=new Plan{AutoUpdate=false,RejectUnknown=true,AutoChildren=true,Dark=true};
        plan.Nets.Add(new Network("example","Example","Hysteria 2","{}"));
        plan.Routes[app]=new Link("example",true);
        plan.Sites["browser.exe"]=new SiteRule(1,new[]{"example.org"},true);
        plan.Offline.Add("offline.exe");
        plan.Subscriptions.Add(new SubscriptionItem("s","https://example.org/demo","Test",""));
        plan.SaveTo(old);
        var before=Updater.ComputeSha256Hex(old);
        var migrated=Plan.ReadSnapshot(dir);
        Check(migrated.Routes[app].Locked && migrated.RejectUnknown && !migrated.AutoUpdate &&
            migrated.AutoChildren && migrated.Offline.Contains("offline.exe") && migrated.Sites.Count==1 &&
            migrated.Subscriptions.Single().Url=="https://example.org/demo" && before==Updater.ComputeSha256Hex(old),
            "Profile migration");
        migrated.Routes.Clear();
        migrated.SaveTo(Plan.SelectProfile(dir)!);
        Check(Plan.ReadSnapshot(dir).Routes.Count==0 && before==Updater.ComputeSha256Hex(old),"Re-import");
    }

    static void Rollback(string dir)
    {
        string next=Path.Combine(dir,"new");
        static string Read(string root) => File.ReadAllText(Path.Combine(root,"App","Flowseal","asset"));
        static void Set(string root,string name)
        {
            Directory.CreateDirectory(Path.Combine(root,"App","Flowseal"));
            File.WriteAllText(Path.Combine(root,"App","Flowseal","asset"),name);
            File.WriteAllText(Path.Combine(root,"iZolate.exe"),name);
        }
        Set(dir,"old");Set(next,"new");
        Reject(()=>UpdateSwap.Swap(dir,next,Path.Combine(dir,"failed"),()=>{
            Check(Read(dir)=="new","Wrong trial build");
            throw new InvalidDataException("Simulated startup failure");
        }));
        Check(Read(dir)=="old" && Read(next)=="new" &&
            File.ReadAllText(Path.Combine(dir,"iZolate.exe"))=="old","Rollback");
        var backup=Path.Combine(dir,"backup");
        UpdateSwap.Swap(dir,next,backup,()=>Check(Read(dir)=="new","Replacement"));
        Check(Read(backup)=="old" && File.ReadAllText(Path.Combine(backup,"iZolate.exe"))=="old","Backup");
    }
}
