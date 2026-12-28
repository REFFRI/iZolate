using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

sealed record ProcInfo(int Id, int Parent, long Started, string File);
static class Families
{
    static readonly StringComparer Eq = StringComparer.OrdinalIgnoreCase;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Entry
    {
        public uint Size, Usage;
        public int Id;
        public UIntPtr Heap;
        public uint Module, Threads;
        public int Parent, Priority;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [DllImport("kernel32", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32", SetLastError = true)] static extern bool Process32FirstW(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32", SetLastError = true)] static extern bool Process32NextW(IntPtr snapshot, ref Entry entry);
    [DllImport("kernel32")] static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32")] static extern bool GetProcessTimes(IntPtr handle, out long created, out long exit, out long kernel, out long user);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int length);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr handle);

    public static List<ProcInfo> Scan()
    {
        var result = new List<ProcInfo>();
        var snap = CreateToolhelp32Snapshot(2, 0);
        if (snap == new IntPtr(-1)) throw new Win32Exception();
        try
        {
            var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>() };
            if (!Process32FirstW(snap, ref entry)) throw new Win32Exception();
            var name = new StringBuilder(32768);
            do
            {
                var h = OpenProcess(4096, false, entry.Id);
                if (h == IntPtr.Zero) continue;
                try
                {
                    int length = name.Capacity; name.Clear();
                    if (GetProcessTimes(h, out long created, out _, out _, out _) && QueryFullProcessImageName(h, 0, name, ref length))
                        result.Add(new(entry.Id, entry.Parent, created, name.ToString()));
                }
                finally { CloseHandle(h); }
            } while (Process32NextW(snap, ref entry));
        }
        finally { CloseHandle(snap); }
        return result;
    }

    static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly HashSet<string> Shared = new(new[]{
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),"Downloads"),Path.TrimEndingDirectorySeparator(Path.GetTempPath())
    }, Eq);
    static bool Under(string path, string folder) => path.StartsWith(Path.TrimEndingDirectorySeparator(folder) + "\\", StringComparison.OrdinalIgnoreCase);
    static bool Local(string owner, string child)
    {
        var folder = Path.GetDirectoryName(owner);
        if (string.IsNullOrEmpty(folder) || !Path.IsPathFullyQualified(owner) || Path.GetPathRoot(owner) == folder || Shared.Contains(folder) ||
           Under(owner, Windows) || Under(child, AppContext.BaseDirectory) || Under(owner, AppContext.BaseDirectory) ||
           Eq.Equals(owner, child) || !child.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        return Under(child, folder);
    }
    // A path is a routing key, not a PID. Every live instance must agree on one owner.
    public static Dictionary<string, string> Resolve(Plan plan, IEnumerable<ProcInfo> processes, Func<string, bool>? exists = null)
    {
        var result = new Dictionary<string, string>(Eq);
        if (!plan.AutoChildren) { plan.LastOwners.Clear(); return result; }
        exists ??= File.Exists;
        var nodes = processes.ToDictionary(p => p.Id);
        bool Independent(string path) => plan.Routes.ContainsKey(path) || plan.Separate.Contains(path) || plan.Sites.ContainsKey(path) || plan.Offline.Contains(path);
        string? Prior(ProcInfo process)
        {
            if (plan.LastOwners.TryGetValue(process, out var owner) &&
                plan.Routes.ContainsKey(owner)) return owner;
            return null;
        }
        string? Find(ProcInfo p)
        {
            for (int depth = 0; depth < 48; depth++)
            {
                if (p.Id == p.Parent) return null;
                if (!nodes.TryGetValue(p.Parent, out var parent) || parent.Started > p.Started) return Prior(p);
                if (Path.GetFileName(parent.File).ToLowerInvariant() is "explorer.exe" or "services.exe" or "svchost.exe" or
                    "wininit.exe" or "winlogon.exe" or "sihost.exe" or "shellexperiencehost.exe" or "startmenuexperiencehost.exe" or "izolate.exe") return null;
                if (plan.Routes.ContainsKey(parent.File)) return parent.File;
                if (Independent(parent.File)) return null;
                p = parent;
            }
            return null;
        }
        // Instance associations are never serialized to plan.dat. Two WebView2
        // network services may have the same path and different owners.
        var instances = new Dictionary<ProcInfo,string>();
        var seen = new HashSet<string>(Eq);
        foreach (var group in nodes.Values.GroupBy(p => p.File, Eq))
        {
            var child = group.Key; seen.Add(child);
            if (Independent(child)) continue;
            foreach(var instance in group)
                if(Find(instance) is string routed) instances[instance]=routed;
            var owner = instances.GetValueOrDefault(group.First());
            if (owner != null && Local(owner, child) && group.All(n => Eq.Equals(instances.GetValueOrDefault(n), owner)))
                result[child] = owner;
        }
        plan.LastOwners = instances;
        foreach (var (child, owner) in plan.Children)
            if (!seen.Contains(child) && !Independent(child) && plan.Routes.ContainsKey(owner) && Local(owner, child) && exists(child))
                result[child] = owner;
        return result;
    }
    public static bool Same(Dictionary<string, string> a, Dictionary<string, string> b) => a.Count == b.Count && a.All(x => b.TryGetValue(x.Key, out var owner) && Eq.Equals(owner, x.Value));
    public static string[] Paths(Plan plan, string root) => plan.Children.Where(x => Eq.Equals(x.Value, root)).Select(x => x.Key).OrderBy(x => x, Eq).Prepend(root).ToArray();
}

// sing-box watches local rule-set files. The list of networks is fixed for the
// session, but any number of new application paths can join those networks.
sealed partial class FamilyFiles : IDisposable
{
    readonly Dictionary<string,(string File,string Json)> entries = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,string> groups = new(StringComparer.Ordinal);
    readonly string folder = Path.Combine(Path.GetTempPath(), "iZolate-" + Guid.NewGuid().ToString("N"));
    public string PolicyPath => Path.Combine(folder,"instances.json");
    string lastPolicy="";
    public void Policy(Plan plan)
    {
        Directory.CreateDirectory(folder);
        var json=JsonSerializer.Serialize(new {
            Routes=plan.AutoChildren ? plan.Routes.Keys.Where(k=>!plan.Offline.Contains(k)).ToArray() : Array.Empty<string>(),
            Independent=plan.Separate.Concat(plan.Offline).Concat(plan.Sites.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            Known=plan.LastOwners.Where(pair=>plan.AutoChildren && plan.Routes.ContainsKey(pair.Value))
                .OrderBy(pair=>pair.Key.Id).Select(pair=>new { PID=pair.Key.Id,pair.Key.Started,pair.Key.File,Owner=pair.Value }).ToArray()
        });
        if (json==lastPolicy) return;
        File.WriteAllText(PolicyPath+".tmp",json);
        File.Move(PolicyPath+".tmp",PolicyPath,true);
        lastPolicy=json;
    }
    public void DirectFallback(JsonArray sets)
    {
        sets.Add(Create("ipv6-vpn","ipv6-vpn",Array.Empty<string>()));
    }
    JsonObject Create(string key,string tag,string[] paths)
    {
        Directory.CreateDirectory(folder);
        string file=Path.Combine(folder,tag+".json");
        entries[key]=(file,"");
        Write(key,paths);
        return new JsonObject { ["type"]="local", ["format"]="source", ["tag"]=tag, ["path"]=file };
    }
    public JsonObject Add(string path,string tag)
        => Create(path,"family-"+tag,new[]{path});

    public void AddNetworks(Plan plan,JsonArray sets,JsonArray rules)
    {
        foreach(string id in plan.Nets.Select(n=>n.Id).Append(""))
        {
            string tag="late-"+groups.Count;
            groups.Add(id,tag);
            sets.Add(Create(tag,tag,Array.Empty<string>()));
            rules.Add(new JsonObject{["rule_set"]=tag,["action"]="route",["outbound"]=id==""?"direct":id});
        }
    }

    void Write(string key,string[] paths)
    {
        var entry=entries[key];
        // Never emit an empty condition (some engines interpret it as match-all).
        if(paths.Length==0)paths=new[]{Path.Combine(folder,"unused.exe")};
        var json=JsonSerializer.Serialize(new{version=3,rules=new[]{new{process_path=paths}}});
        if(json==entry.Json)return;
        File.WriteAllText(entry.File+".tmp",json);
        File.Move(entry.File+".tmp",entry.File,true);
        entries[key]=(entry.File,json);
    }

    public void Refresh(Plan plan,
        IReadOnlyDictionary<string,string> late, string? first=null)
    {
        var buckets=groups.Keys.ToDictionary(id=>id,_=>new List<string>());
        foreach(var (path,id) in late)
        {
            buckets[id].Add(path);
        }
        // Install the new destination before removing the old match.
        void Publish(string id)=>Write(groups[id],buckets[id].OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray());
        if(first!=null)Publish(first);
        // Match an inherited flow by the root chosen for its PID. Never add a
        // shared helper path to a global path list.
        if(entries.ContainsKey("ipv6-vpn"))
            Write("ipv6-vpn",plan.Routes.Keys.Where(path=>!plan.Offline.Contains(path)).ToArray());
        foreach(string id in groups.Keys)if(id!=first)Publish(id);
        UpdateSites(plan);
        Policy(plan);
    }
    public void Dispose()
    {
        static void RemoveTemporary(string file)
        {
            try {File.Delete(file);}
            catch(Exception e) when (e is IOException or UnauthorizedAccessException)
            {Health.Settings="Не удалось убрать часть временных файлов правил.";}
        }
        foreach(var entry in entries.Values)
        {
            RemoveTemporary(entry.File);
            RemoveTemporary(entry.File+".tmp");
        }
        RemoveTemporary(PolicyPath);
        RemoveTemporary(PolicyPath+".tmp");
        try { if(Directory.Exists(folder))Directory.Delete(folder); }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException)
        {Health.Settings="Часть временных файлов ещё занята.";}
    }
}
