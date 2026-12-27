using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using System.Threading.Tasks;

public partial class Board
{
    bool scanning, pendingRender;
    string? familyError;
    List<ProcInfo> processes = new();
    List<AppRow> windows = new();
    readonly HashSet<string> manual = new(StringComparer.OrdinalIgnoreCase);
    void WatchFamilies()
    {
        if (sampleData) return;
        var watcher = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(1250) };
        watcher.Tick += (_, _) => { if (Engine.Running || IsVisible) _ = ScanFamilies(); };
        Loaded += (_, _) => { watcher.Start(); _ = ScanFamilies(); };
        Closed += (_, _) => watcher.Stop();
    }
    void UpdateRows(bool force)
    {
        var next = Desktop.Rows(windows, processes, plan, all);
        foreach (var path in manual)
            if (!next.Any(x => StringComparer.OrdinalIgnoreCase.Equals(x.Path,path)))
                next.Add(new(path,"Добавлено вручную",default,0));
        bool changed = !rows.SequenceEqual(next);
        if (changed)
        {
            // Title changes alone (e.g. media players) should not recreate every card.
            pendingRender |= rows.Count != next.Count || rows.Where((r,i) =>
                r.Handle != next[i].Handle || r.Pid != next[i].Pid || r.Path != next[i].Path || r.Owner != next[i].Owner ||
                (search.Text.Length != 0 && r.Title != next[i].Title)).Any();
            rows = next;
            TrackAppHistory(windows);
        }
        if(page==1 && !force && !busy && openDialogs==0 && !listedBrowsers.SequenceEqual(BrowserPaths(),StringComparer.OrdinalIgnoreCase))
        {
            if(domainBox?.IsKeyboardFocusWithin!=true)RefreshPage();
        }
        if (force || (pendingRender && IsVisible && page == 0 && dragId == null &&
            System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Released &&
            !targets.Keys.Any(card => card.ContextMenu?.IsOpen == true)))
        {
            Render();
            pendingRender = false;
        }
    }
    async Task ScanFamilies()
    {
        if (scanning || sampleData || busy || exiting) return;
        scanning = true;
        try
        {
            bool visible = IsVisible;
            var snapshot = await Task.Run(() => (Procs: Families.Scan(), Windows: visible ? Desktop.Scan(false) : null));
            if (busy || exiting) return;
            processes = snapshot.Procs;
            if (plan.AutoChildren && (plan.Routes.Count != 0 || plan.Children.Count != 0 || plan.LastOwners.Count != 0))
            {
                var last = plan.LastOwners;
                var children = Families.Resolve(plan, processes);
                if(last.Count!=plan.LastOwners.Count || last.Any(p=>plan.LastOwners.GetValueOrDefault(p.Key)!=p.Value))
                {
                    Engine.Live?.RefreshInstances(plan);
                    pendingRender=true;
                }
                if (!Families.Same(children, plan.Children) || familyError != null)
                {
                    plan.Children = children;
                    Engine.Live?.RefreshFamilies(plan);
                    plan.Save();
                    pendingRender = true;
                }
            }
            if (snapshot.Windows != null && IsVisible)
            {
                windows = snapshot.Windows;
                UpdateRows(false);
            }
            familyError = null;
        }
        catch (Exception ex)
        {
            familyError = "Не удалось обновить процессы. " + ex.Message;
            tip.Text = familyError;
        }
        finally { scanning = false; }
    }
    string FamilyReport()
    {
        if (familyError != null) return "\n\n" + familyError;
        if (!plan.AutoChildren) return "\n\nОбщий маршрут для дочерних процессов выключен.";
        var groups = plan.LastOwners.GroupBy(p => p.Value, StringComparer.OrdinalIgnoreCase)
            .Select(g => Path.GetFileName(g.Key) + " → " + string.Join(", ", g.GroupBy(x=>Path.GetFileName(x.Key.File))
                .Select(x=>x.Key+" × "+x.Count())));
        return "\n\nДочерние процессы с общим маршрутом · " + plan.LastOwners.Count +
            (plan.LastOwners.Count > 0 ? "\n" + string.Join("\n", groups) : "");
    }
    void SetRoute(string path, string id, bool locked, bool refresh = true)
    {
        plan.Automatic.Remove(path);
        if (id == "")
        {
            if (Engine.Running || plan.Children.ContainsKey(path) || plan.Routes.ContainsKey(path) || plan.LastOwners.Keys.Any(p=>p.File.Equals(path,StringComparison.OrdinalIgnoreCase))) plan.Separate.Add(path);
            plan.Routes.Remove(path);
        }
        else
        {
            plan.Separate.Remove(path);
            plan.Routes[path] = new Link(id, locked);
        }
        plan.Children.Remove(path);
        foreach(var cached in plan.LastOwners.Where(p=>!plan.Routes.ContainsKey(p.Value) || p.Key.File.Equals(path,StringComparison.OrdinalIgnoreCase)).ToList())
            plan.LastOwners.Remove(cached.Key);
        foreach (var child in plan.Children.Where(x => !plan.Routes.ContainsKey(x.Value)).Select(x => x.Key).ToList()) plan.Children.Remove(child);
        if (refresh) Engine.Live?.RefreshFamilies(plan);
    }
}
