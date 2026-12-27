using System;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Interop;
record AppRow(string Path, string Title, IntPtr Handle, int Pid, string? Owner=null);
static class Desktop
{
    delegate bool Callback(IntPtr h, IntPtr arg);
    [DllImport("user32")] static extern bool EnumWindows(Callback callback, IntPtr arg);
    [DllImport("user32")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr hwnd, StringBuilder title, int n);
    [DllImport("user32")] static extern int GetWindowThreadProcessId(IntPtr h, out int id);
    [DllImport("kernel32")] static extern IntPtr OpenProcess(int access, bool inherit, int id);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int length);
    [DllImport("kernel32")] static extern bool CloseHandle(IntPtr h);
    [DllImport("dwmapi")] static extern int DwmGetWindowAttribute(IntPtr h, int key, out int v, int len);
    public static string PathOf(int id)
    {
        var h = OpenProcess(4096, false, id); if (h == default) return "";
        try { int n = 2048; var s = new StringBuilder(n); return QueryFullProcessImageName(h, 0, s, ref n) ? s.ToString() : ""; } finally { CloseHandle(h); }
    }
    public static List<AppRow> Scan(bool all)
    {
        var list = new List<AppRow>();
        EnumWindows((h, a) =>
        {
            if (!IsWindowVisible(h) || DwmGetWindowAttribute(h, 14, out var hidden, 4) == 0 && hidden != 0) return true;
            var t = new StringBuilder(512); if (GetWindowText(h, t, 512) == 0) return true;
            GetWindowThreadProcessId(h, out var id); var path = PathOf(id);
            if (id != Environment.ProcessId && path != "" && t.ToString() != "Program Manager") list.Add(new(path, t.ToString(), h, id));
            return true;
        }, default);
        if (all) foreach (var p in Process.GetProcesses()) using (p)
                {
                    if (p.Id == Environment.ProcessId || list.Any(x => x.Pid == p.Id)) continue;
                    var path = PathOf(p.Id); if (path != "") list.Add(new(path, "Фоновый процесс", default, p.Id));
                }
        return list;
    }
    public static List<AppRow> Rows(IEnumerable<AppRow> windows, IEnumerable<ProcInfo> processes, Plan plan, bool all)
    {
        var owners=plan.LastOwners.ToDictionary(x=>x.Key.Id,x=>x.Value);
        var list = windows.Select(w=>w with { Owner=owners.GetValueOrDefault(w.Pid) }).ToList();
        var shown = list.Select(w => w.Pid).ToHashSet();
        var visible = list.Select(w => w.Path).Concat(plan.Routes.Keys).Concat(plan.Children.Keys)
            .Concat(plan.Sites.Keys).Concat(plan.Offline).Concat(plan.Separate).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var proc in processes)
            if (proc.Id != Environment.ProcessId && (all || owners.ContainsKey(proc.Id) || visible.Contains(proc.File)) && shown.Add(proc.Id))
                list.Add(new(proc.File, "Фоновый процесс", default, proc.Id,owners.GetValueOrDefault(proc.Id)));
        return list.OrderBy(w => w.Path,StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Handle == default)
            .ThenBy(w => w.Pid).ThenBy(w => w.Handle.ToInt64()).ToList();
    }

    static Dictionary<string, ImageSource> icons = new();
    public static ImageSource? Icon(string path)
    {
        if (icons.TryGetValue(path, out var icon)) return icon;
        try { using var i = System.Drawing.Icon.ExtractAssociatedIcon(path); if (i != null) return icons[path] = Imaging.CreateBitmapSourceFromHIcon(i.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions()); } catch { }
        return null;
    }
}
