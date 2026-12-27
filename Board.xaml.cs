using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Threading;
using System.Windows.Shapes;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Path = System.IO.Path;
using Microsoft.Win32;

public partial class Board : Window
{
    bool sampleData;
    Plan plan = new();
    List<AppRow> rows = new();
    string? selected;
    bool all, busy;
    Dictionary<string, Border> outputs = new();
    List<(Border box, string id, bool chosen)> inputs = new();
    string[] colors = { "#4055ED", "#008979", "#AD5B1D", "#8951CE", "#BD407B", "#2175AA" };
    string ColorOf(string id) => id == "" ? "#73849B" : colors[Math.Max(0, plan.Nets.FindIndex(n => n.Id == id)) % colors.Length];
    static SolidColorBrush B(string v) => new((Color)ColorConverter.ConvertFromString(Palette(v)));
    static TextBlock T(string text, double size = 14, string color = "#19253A", bool bold = false) => new() { Text = text, FontSize = size, Foreground = B(color), FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
    static Button Btn(string label, Action action, bool primary = false)
    {
        var b = new Button { Content = label, Margin = new Thickness(5, 0, 0, 0) };
        if (primary) b.Style = (Style)Application.Current.FindResource("primary");
        b.Click += (s, e) => action(); return b;
    }
    static void Put(DockPanel panel, UIElement item, Dock dock = Dock.Left) { DockPanel.SetDock(item, dock); panel.Children.Add(item); }
    static Border Card(Brush stroke) => new() { Height = 76, Background = B("#FFFFFF"), BorderBrush = stroke, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Padding = new Thickness(14, 0, 12, 0), Margin = new Thickness(0, 0, 0, 10), Cursor = Cursors.Hand };
    static StackPanel Caption(string name, string detail)
    {
        var p = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; p.Children.Add(T(name, 15, bold: true));
        var d = T(detail, 12, "#66748A"); d.Margin = new Thickness(0, 4, 0, 0); p.Children.Add(d); return p;
    }
    bool Edit() => !busy && !Engine.Started;
    bool RouteEdit() => !busy && (!Engine.Started || Engine.Running);
    public void Snapshot(bool night = false)
    {
        plan = new Plan { Dark = night }; Theme();
        plan.Nets.AddRange(new[] { new Network("a", "Франкфурт", "Hysteria 2", ""), ZapProfile.Read("general (ALT3).bat") with { Id = "b" }, new Network("c", "Амстердам", "VLESS", "") });
        string[] names = { "Discord", "Chrome", "Firefox", "Spotify", "Steam", "Telegram", "Explorer" };
        string[] details = { "Общий канал", "Музыка и подкасты", "Новая вкладка", "Моя медиатека", "Библиотека", "Чаты", "Загрузки" };
        string[] ids = { "a", "b", "", "c", "", "a", "" };
        for (int i = 0; i < names.Length; i++) { var r = new AppRow(names[i] + ".exe", details[i], default, 2180 + i * 352); rows.Add(r); if (ids[i] != "") plan.Routes[r.Path] = new(ids[i], i == 0); }
        rows.Add(new AppRow("Chrome.exe", "Фоновый процесс", default, 3122)); Render(); if (inputs.Count != 7) throw new Exception("grouping"); var g = (Grid)Content; Content = null; g.Margin = new Thickness(0); g.Background = B("#F4F6FA");
        if (night) { demoTraffic=true; MeterLayout(); downRate.Text="↓  12,4 МБ/с"; upRate.Text="↑  1,8 МБ/с"; status.Text = "●  Включено"; status.Foreground = B("#008979"); start.Content = "Выключить"; measurements["a"].Text = "Hysteria 2  ·  38 мс"; measurements["c"].Text = "VLESS  ·  47 мс"; }
        var root = new Border { Child = g, Background = B("#F4F6FA") };
        root.Measure(new Size(1330, 820)); root.Arrange(new Rect(0, 0, 1330, 820)); root.UpdateLayout(); Draw(); root.UpdateLayout();
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(1330, 820, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(root); var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var f = File.Create(night ? "dark.png" : "preview.png"); png.Save(f);
        if (night)
        {
            var menu = inputs[0].box.ContextMenu;
            menu.Measure(new Size(400, 350));
            menu.Arrange(new Rect(menu.DesiredSize));
            menu.UpdateLayout();
            var menuBitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(menu.ActualWidth), (int)Math.Ceiling(menu.ActualHeight), 96, 96, PixelFormats.Pbgra32);
            menuBitmap.Render(menu);
            var image = new System.Windows.Media.Imaging.PngBitmapEncoder();
            image.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(menuBitmap));
            using var file = File.Create("app-menu.png");
            image.Save(file);

        }
        if(night)
        {
            plan.HiddenApps.Add("HiddenA.exe");plan.HiddenApps.Add("HiddenB.exe");
            for(int i=1;i<=8;i++)plan.AppHistory["Closed"+i+".exe"]=new RecentApp("Closed"+i+".exe","Recent",1);
            for(int i=0;i<9;i++)rows.Add(new AppRow("Background"+i+".exe","Фоновый процесс",default,1000+i));
            for(int i=0;i<6;i++)plan.Nets.Add(new Network("extra"+i,"VPN "+i,"Hysteria 2",""));
            Render();railWidth.Width=new GridLength(68);brand.Visibility=Visibility.Collapsed;
            foreach(var button in rail){var panel=(StackPanel)button.Content;panel.Width=39;panel.Children[1].Visibility=Visibility.Collapsed;}
            MeterLayout();status.Text="●  Включено";status.Foreground=B("#008979");start.Content="Выключить";
            measurements["a"].Text="Hysteria 2  ·  38 мс";measurements["c"].Text="VLESS  ·  47 мс";
            root.Measure(new Size(1060,685));root.Arrange(new Rect(0,0,1060,685));root.UpdateLayout();Draw();root.UpdateLayout();
            CheckColumns();
            var compact=new System.Windows.Media.Imaging.RenderTargetBitmap(1060,685,96,96,PixelFormats.Pbgra32);
            compact.Render(root);var enc=new System.Windows.Media.Imaging.PngBitmapEncoder();enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(compact));
            using(var target=File.Create("compact.png"))enc.Save(target);
            plan.Nets.RemoveRange(3,6);rows.RemoveAll(r=>r.Path.StartsWith("Background"));plan.HiddenApps.Clear();plan.AppHistory.Clear();
            RailLayout();root.Measure(new Size(1330,820));root.Arrange(new Rect(0,0,1330,820));root.UpdateLayout();
            SnapshotRules(root);
            SetMark(); Navigate(2); root.UpdateLayout();
            status.Text="●  Включено";status.Foreground=B("#008979");start.Content="Выключить";root.UpdateLayout();
            var promo=new System.Windows.Media.Imaging.RenderTargetBitmap(1330,820,96,96,PixelFormats.Pbgra32);
            promo.Render(root);var promoPng=new System.Windows.Media.Imaging.PngBitmapEncoder();promoPng.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(promo));
            using(var target=File.Create("vpn.png"))promoPng.Save(target);
        }
    }
    public Board(bool sample = false)
    {
        Width=Math.Min(Width,SystemParameters.WorkArea.Width);
        Height=Math.Min(Height,SystemParameters.WorkArea.Height);
        sampleData = sample; if (!sample) plan = Plan.Load(); InitializeComponent(); Application.Current.Resources = Resources; Theme(); SetupRail(); ConnectInput(); WatchFamilies(); if (!sample) InstallShell();
        Loaded += (s, e) =>
        {
            Reload();
            if (!sampleData)
            {
                StartUpdateChecks();
            }
        };
        SizeChanged += (s, e) => { RailLayout(); Draw(); };
        left.SizeChanged+=(_,_)=>AlignHeaders();
        right.SizeChanged+=(_,_)=>AlignHeaders();
        nets.SizeChanged+=(_,_)=>AlignHeaders();
        apps.SizeChanged+=(_,_)=>AlignHeaders();
        KeyDown += (s, e) => { if (e.Key == Key.Escape) { if (page != 0) Navigate(0); CancelDrag(); selected = null; Render(); } if (e.Key == Key.F5) Reload(); };
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (s, e) => { UpdateHeader(); _ = MonitorTick(); if (!busy && Engine.ZapLost) { Engine.StopZap(); Render(); status.Text = "Zapret 2 остановлен"; tip.Text = "Маршрут Zapret недоступен. Переподключи профиль. Остальные маршруты продолжают работать."; } if (!busy && Engine.Started && !Engine.Running) { try { Engine.Stop(plan); } catch (Exception ex) { Error(ex); } Render(); status.Text = "Ядро остановилось · проверь блокировки"; } }; timer.Start();
    }
    void TrackAppHistory(IEnumerable<AppRow> scanned)
    {
        if (sampleData) return;
        long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        bool addedNew = false;
        foreach (var r in scanned.Where(x => x.Handle != default && !string.IsNullOrWhiteSpace(x.Path) && File.Exists(x.Path)))
        {
            if (r.Path.StartsWith(AppContext.BaseDirectory, StringComparison.OrdinalIgnoreCase)) continue;
            if (!plan.AppHistory.ContainsKey(r.Path)) addedNew = true;
            plan.AppHistory[r.Path] = new RecentApp(r.Path, r.Title, now);
        }
        if (plan.AppHistory.Count > 120)
        {
            foreach (var oldKey in plan.AppHistory.Values.OrderByDescending(v => v.SeenUnix).Skip(120).Select(v => v.Path).ToList())
                plan.AppHistory.Remove(oldKey);
        }
        if (addedNew) { try { plan.Save(); } catch { } }
    }
    static string FormatHistorySubtitle(RecentApp item)
    {
        var local = DateTimeOffset.FromUnixTimeSeconds(item.SeenUnix).ToLocalTime();
        string when = local.Date == DateTime.Now.Date ? "сегодня в " + local.ToString("HH:mm") : local.ToString("dd.MM HH:mm");
        return string.IsNullOrWhiteSpace(item.Title) ? "В истории · " + when : $"В истории ({when}) · {item.Title}";
    }
    void Reload()
    {
        if (sampleData) { Render(); return; }
        UpdateRows(true);
        _ = ScanFamilies();
    }
    void Toggle(object sender, RoutedEventArgs e) { all = !all; toggle.Content = all ? "Только окна" : "Процессы"; Reload(); }
    void ToggleHistory(object sender, RoutedEventArgs e) { plan.ShowHistory = !plan.ShowHistory; Save(); }
    void RefreshClick(object sender, RoutedEventArgs e) => Reload();
    void Search(object sender, TextChangedEventArgs e) { if (IsLoaded) Render(); }
    void Scroll(object sender, ScrollChangedEventArgs e) { AlignHeaders(); Draw(); }
    void Save() { try { if (!sampleData) plan.Save(); } catch (Exception ex) { Error(ex); } Render(); }
    Border BuildNetworkCard(Network n)
    {
        var c = ColorOf(n.Id); bool active = selected == n.Id;
        var box = Card(B(active ? c : "#DFE5EF"));
        if (active) { box.Background = B("#EFF2FF"); box.BorderThickness = new Thickness(2); }
        if (n.Id == "") box.Margin = new Thickness(0);
        var p = new DockPanel(); box.Child = p;
        Put(p, Badge(n, c));
        if (n.Id != "") { var del = Btn("×", () => Remove(n)); del.Padding = new Thickness(7, 3, 7, 3); del.ToolTip = "Удалить сеть"; del.BorderThickness = new Thickness(0); Put(p, del, Dock.Right); }
        if (n.Program != null)
        {
            var edit = Btn("⋯", () => ChangePreset(n)); edit.Padding = new Thickness(3); edit.Margin = new Thickness(0); edit.ToolTip = "Сменить или подобрать профиль"; edit.BorderThickness = new Thickness(0); Put(p, edit, Dock.Right);
        }
        Put(p, NetworkCaption(n)); box.ToolTip = n.Title + " · Выбери или перетащи к приложению";
        box.MouseEnter+=(_,_)=>{if(dragId==null)Highlight();};
        box.MouseLeave+=(_,_)=>{if(dragId==null)Highlight();};
        Lift(box);
        outputs[n.Id] = box;
        return box;
    }
    void Render()
    {
        start.Content = Engine.Started ? "Выключить" : "Включить"; start.IsEnabled = !busy;
        hint.Visibility = search.Text == "" ? Visibility.Visible : Visibility.Hidden;
        hiddenBtn.Content=$"Скрытые ({plan.HiddenApps.Count})";
        hiddenBtn.Visibility=plan.HiddenApps.Count>0 && page==0?Visibility.Visible:Visibility.Collapsed;
        if (historyBtn != null)
        {
            int closedHist = plan.AppHistory.Keys.Count(k => !rows.Any(r => r.Path.Equals(k, StringComparison.OrdinalIgnoreCase)) && !plan.Routes.ContainsKey(k) && !plan.Offline.Contains(k) && !plan.HiddenApps.Contains(k));
            historyBtn.Content = plan.ShowHistory ? "История ●" : (closedHist > 0 ? $"История ({closedHist})" : "История");
            historyBtn.BorderBrush = B(plan.ShowHistory ? "#008979" : "#DFE5EF");
        }
        if (dragId != null) CancelDrag();
        targets.Clear(); measurements.Clear(); outputs.Clear(); inputs.Clear(); nets.Children.Clear(); apps.Children.Clear();
        providerHost.Child = null;

        // Top scrollable list: VPNs & Zapret profiles
        foreach (var n in plan.Nets) nets.Children.Add(BuildNetworkCard(n));
        if (plan.Nets.Count == 0)
        {
            var emptyHint = Note("Добавь VPN-ключ, подписку или Запрет через «＋ Сеть».");
            emptyHint.Margin = new Thickness(4, 6, 4, 6);
            nets.Children.Add(emptyHint);
        }

        // Bottom dedicated block: Provider (direct) — keeps direct wires at the bottom without crossing VPN wires
        providerHost.Child = BuildNetworkCard(new Network("", "Провайдер", "Напрямую", ""));

        var list = new List<AppRow>(rows);
        var historyOnlyPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in plan.Routes.Keys.Concat(plan.Offline))
            if (!list.Any(r => r.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            {
                string sub = plan.AppHistory.TryGetValue(path, out var h) && File.Exists(path)
                    ? "Закрыто · " + h.Title
                    : (File.Exists(path) ? "Окно закрыто" : "Файл не найден");
                list.Add(new(path, sub, default, 0));
            }
        if (plan.ShowHistory)
        {
            foreach (var h in plan.AppHistory.Values.OrderByDescending(x => x.SeenUnix))
            {
                if (!list.Any(r => r.Path.Equals(h.Path, StringComparison.OrdinalIgnoreCase)) && (sampleData || File.Exists(h.Path)))
                {
                    list.Add(new(h.Path, FormatHistorySubtitle(h), default, 0));
                    historyOnlyPaths.Add(h.Path);
                }
            }
        }

        int RouteSortRank(string path)
        {
            if (plan.Offline.Contains(path)) return -1;
            var owner = plan.Children.GetValueOrDefault(path);
            var activeId = owner == null ? plan.Routes.GetValueOrDefault(path)?.Id ?? "" : plan.Routes.GetValueOrDefault(owner)?.Id ?? "";
            if (activeId == "") return int.MaxValue; // Provider apps at the bottom, aligned with bottom Provider card
            int idx = plan.Nets.FindIndex(n => n.Id == activeId);
            return idx >= 0 ? idx : int.MaxValue - 1;
        }

        string DisplayPath(AppRow x)
        {
            var ownerPath=x.Owner??plan.Children.GetValueOrDefault(x.Path);
            return !all && ownerPath!=null && !plan.HiddenApps.Contains(ownerPath) ? ownerPath : x.Path;
        }
        var grouped = list
            .Where(x => !plan.HiddenApps.Contains(x.Path))
            .GroupBy(x => DisplayPath(x) + (all ? "\0" + x.Owner : ""),StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Any(x => (x.Title + " " + Path.GetFileName(x.Path) + " " + x.Pid).Contains(search.Text, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(g => RouteSortRank(g.First().Owner??DisplayPath(g.First())))
            .ThenByDescending(g => g.Any(m => m.Pid != 0))
            .ThenBy(g => Path.GetFileName(DisplayPath(g.First())), StringComparer.OrdinalIgnoreCase);

        foreach (var group in grouped)
        {
            var members = group.OrderByDescending(x => x.Path.Equals(DisplayPath(x),StringComparison.OrdinalIgnoreCase)).ToList(); var r = members.First(); bool open = expanded.Contains(r.Path);
            var link = plan.Routes.GetValueOrDefault(r.Path, new Link("", false));
            bool offline = plan.Offline.Contains(r.Path);
            bool histOnly = historyOnlyPaths.Contains(r.Path);
            var owner = r.Owner??plan.Children.GetValueOrDefault(r.Path);
            var activeId = owner == null ? link.Id : plan.Routes.GetValueOrDefault(owner)?.Id ?? link.Id;
            var net = plan.Nets.Find(n => n.Id == activeId); var c = offline ? "#BD407B" : ColorOf(activeId);
            var box = Card(B("#DFE5EF")); var p = new DockPanel(); box.Child = p; box.ToolTip = r.Path;
            if (members.Count > 1)
            {
                var arrow = Btn(open ? "⌄" : "›", () => { if (!expanded.Add(r.Path)) expanded.Remove(r.Path); Render(); });
                arrow.VerticalAlignment = VerticalAlignment.Center; arrow.Height = 32; arrow.FontSize = 20; arrow.Padding = new Thickness(7, 0, 7, 3); arrow.Margin = new Thickness(0, 0, 7, 0); arrow.ToolTip = "Показать окна и процессы"; Put(p, arrow);
            }
            Put(p, MakeIcon(r));
            Put(p, AppActions(box, r.Path, link, offline, histOnly), Dock.Right);
            Put(p, new Border { Child = T(offline ? "Без сети" : net?.Program != null ? "Запрет · " + Path.GetFileNameWithoutExtension(net.Program.Preset).Replace("general (", "").TrimEnd(')') : (plan.Automatic.Contains(r.Path) ? "Авто · " : "") + (net?.Title ?? "Напрямую"), 12, c, true), MaxWidth = 135, CornerRadius = new CornerRadius(8), Padding = new Thickness(9, 5, 9, 5), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0), Background = new SolidColorBrush(B(c).Color) { Opacity = .08 } }, Dock.Right);
            Put(p, Caption(Path.GetFileNameWithoutExtension(r.Path), owner != null ? "Сеть от " + Path.GetFileName(owner) : members.Count > 1 ? "Процессов " + members.Where(x => x.Pid != 0).Select(x => x.Pid).Distinct().Count() + "   ·   " + r.Title : r.Pid == 0 ? r.Title : r.Pid + "   ·   " + r.Title));
            box.MouseLeftButtonUp += (s, e) => { if (selected != null && RouteEdit()) Assign(r.Path, selected); };
            box.Cursor=selected==null?Cursors.Arrow:Cursors.Hand;
            Lift(box); targets[box] = r.Path;
            box.MouseEnter += (s, e) => {box.BorderBrush = B(c); if(dragId==null)Highlight();}; box.MouseLeave += (s, e) => {box.BorderBrush = B("#DFE5EF"); if(dragId==null)Highlight();};
            apps.Children.Add(box); inputs.Add((box, offline ? "#off" : activeId, activeId != ""));
            if (open && members.Count > 1) foreach (var row in members)
                {
                    var sub = Card(B("#DFE5EF")); sub.Height = 40; sub.Margin = new Thickness(42, 0, 0, 6); sub.Child = T(Path.GetFileName(row.Path) + (row.Pid == 0 ? "" : "   ·   PID " + row.Pid) + "   ·   " + row.Title, 13);
                    sub.MouseLeftButtonUp += (s, e) => { if (selected != null && RouteEdit()) Assign(row.Path, selected);  };
                    sub.Cursor=selected==null?Cursors.Arrow:Cursors.Hand;
                    apps.Children.Add(sub); targets[sub] = row.Path;
                }
        }
        count.Text = "В списке  " + inputs.Count + "    ·    Правил  " + plan.Routes.Count;
        if (inputs.Count == 0) apps.Children.Add(T("Нет окон. Нажми «История», «Процессы» или «＋ EXE».", 14, "#687895"));
        tip.Text = busy ? "Применяю настройки…" : Engine.Started ? "Перетащи сеть на приложение. Для открытых соединений может потребоваться переподключение." : selected != null ? "Нажми на приложение для подключения.  Esc — отменить." : "Перетащи сеть к приложению. Правило действует на все окна этого EXE.";
        UpdateHeader(); RefreshPage(); Dispatcher.BeginInvoke(new Action(Draw), DispatcherPriority.Loaded);
    }
    void Draw()
    {
        if (wires == null || inputs.Any(i=>!wires.IsDescendantOf(surface)||!i.box.IsDescendantOf(surface))) return; wires.Children.Clear(); pulses.Clear(); links.Clear(); if (page != 0) { SyncClock(); return; }
        void Dot(Point a, string c) { var dot = new Ellipse { Width = 11, Height = 11, Stroke = Brushes.White, StrokeThickness = 2, Fill = B(c) }; Canvas.SetLeft(dot, a.X - 5.5); Canvas.SetTop(dot, a.Y - 5.5); wires.Children.Add(dot); }
        double leftBottom = left.ActualHeight > 0 ? left.ActualHeight : surface.ActualHeight;
        foreach (var (box, id, chosen) in inputs.OrderBy(i => i.chosen))
        {
            var b = Port(box,0);
            if (b.Y < 0 || b.Y > surface.ActualHeight) continue;
            if (id == "#off") { Dot(b, "#BD407B"); continue; }
            if (!outputs.TryGetValue(id, out var from)) continue;
            var a = Port(from,from.ActualWidth);
            if (id != "" && (a.Y < 0 || a.Y > leftBottom)) continue;
            var curve = new Cable(a,b);
            var line = curve.Geometry();
            var color = B(ColorOf(id)); color.Freeze();
            bool focus=box.IsMouseOver||from.IsMouseOver;
            var path=new System.Windows.Shapes.Path { Data=line, Stroke=color, StrokeThickness=focus?4:chosen?3:1.5, Opacity=focus?1:chosen?.83:.32 };
            wires.Children.Add(path);links.Add((from,box,path,chosen));
            if (plan.Animate && (chosen || Engine.Running || demoTraffic)) AddPulse(curve,color,chosen);
            RevealConnection(from,box,path,curve,id);
            Dot(b, ColorOf(id));
        }
        Flow(); SyncClock(); DrawDrag();
        foreach (var (id, box) in outputs)
        {
            var pt = Port(box,box.ActualWidth);
            if (id != "" && (pt.Y < 0 || pt.Y > leftBottom)) continue;
            Dot(pt, ColorOf(id));
        }
    }
    async void Assign(string path, string id)
    {
        if (busy) return;
        if (plan.Offline.Contains(path)) { Notice("Открой «⋯» у приложения и выбери «Вернуть доступ к сети»."); return; }
        if (Engine.Started)
        {
            bool inherited = plan.Children.ContainsKey(path) || plan.LastOwners.Keys.Any(p=>p.File.Equals(path,StringComparison.OrdinalIgnoreCase));
            var live = Engine.Live;
            if (live == null || !Engine.Running) { Notice("Туннель пока недоступен."); return; }
            var previous = plan.Routes.GetValueOrDefault(path, new Link("", false));
            if (previous.Locked && id == "") { Notice("Замок запрещает прямое подключение. Для изменения изоляции сначала выключи iZolate."); return; }
            var dest = plan.Nets.Find(x => x.Id == id);
            if (dest?.Program != null && !Engine.ZapActive && !ConfirmZap(dest)) return;
            if (!inherited && !live.IsLate(path) && id == previous.Id && (dest?.Program == null || Engine.ZapActive)) { selected = null; Render(); return; }
            busy = true; selected = null; Render();
            string result;
            var instances = new Dictionary<ProcInfo,string>(plan.LastOwners);
            var routes = new Dictionary<string,Link>(plan.Routes, StringComparer.OrdinalIgnoreCase);
            var children = new Dictionary<string,string>(plan.Children, StringComparer.OrdinalIgnoreCase);
            var separate = new HashSet<string>(plan.Separate, StringComparer.OrdinalIgnoreCase);
            var auto = new HashSet<string>(plan.Automatic, StringComparer.OrdinalIgnoreCase);
            try
            {
                try { await Engine.PrepareZap(dest); } catch (Exception ex) { Error(ex); return; }
                // Publish a new EXE and its already-running helpers as a single rule set.
                if (!live.IsLate(path)) await live.Change(path, id);
                SetRoute(path, id, previous.Locked, refresh:false);
                if (plan.AutoChildren && processes.Count!=0) plan.Children=Families.Resolve(plan,processes);
                if (live.IsLate(path)) await live.Change(path, id);
                else live.RefreshFamilies(plan);
                QueueConnection(path,id);
                result = live.IsLate(path) ? "Правило передано ядру. Для открытых соединений переподключи само приложение." :
                    "Маршрут изменён. Приложению может понадобиться переподключение.";
                try { plan.Save(); } catch { result = "Маршрут изменён, но сохранить схему на диск не удалось."; }
            }
            catch
            {
                plan.Routes=routes; plan.Children=children; plan.LastOwners=instances; plan.Separate=separate; plan.Automatic=auto;
                try
                {
                    if (!live.IsLate(path)) await live.Change(path, previous.Id);
                    live.RefreshFamilies(plan);
                    result = "Не удалось переключить сеть. Восстановлен прежний маршрут.";
                }
                catch { result = "Не удалось подтвердить маршрут. Проверь подключение и перезапусти iZolate."; Notice(result, "Ошибка маршрута"); }
            }
            finally { Engine.DropUnusedZap(plan); busy = false; Render(); _ = ScanFamilies(); }
            tip.Text = result; return;
        }

        if (plan.Routes.TryGetValue(path, out var old) && old.Locked && id == "" && !Ask("Снять изоляцию в схеме? Уже установленные фильтры сохранятся до запуска TUN или снятия блокировок.")) return;
        SetRoute(path, id, old?.Locked ?? false);
        QueueConnection(path,id);
        selected = null; Save(); _ = ScanFamilies();
    }
    void Lock(string path, Link link) { plan.Routes[path] = link with { Locked = !link.Locked }; Save(); tip.Text = "Замок применяется при включении. После остановки интернет для этого EXE останется заблокирован."; }
    void Remove(Network n)
    {
        if (!Edit()) { Notice("Для изменения списка сетей сначала выключи iZolate."); return; }
        if (plan.Routes.Any(x => x.Value.Id == n.Id)) { Notice("Сначала перенеси приложения в другую сеть."); return; }
        if (Ask("Удалить сеть «" + n.Title + "»?")) { plan.Pool.Remove(n.Id); plan.Nets.Remove(n); readings.Remove(n.Id); readingTips.Remove(n.Id); selected = null; Save(); }
    }
    void Browse(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Приложения|*.exe" }; if (d.ShowDialog(this) != true) return;
        if (plan.HiddenApps.Remove(d.FileName)) Save();
        plan.AppHistory[d.FileName] = new RecentApp(d.FileName, "Добавлено вручную", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        var r = new AppRow(d.FileName, "Добавлено вручную", default, 0); manual.Add(r.Path); if (!rows.Any(x => x.Path.Equals(r.Path,StringComparison.OrdinalIgnoreCase))) rows.Insert(0, r); search.Clear();
        if (selected != null && RouteEdit()) Assign(r.Path, selected); else { Save(); tip.Text="EXE добавлен. Перетащи на него сеть."; }
    }
    static TextBlock Note(string text) { var t = T(text, 13, "#52627C"); t.TextWrapping = TextWrapping.Wrap; t.Margin = new Thickness(0, 10, 0, 10); return t; }
    const string BotUrl="https://t.me/izolate_bot";
    string? sampleLink;
    void OpenTelegramBot(object sender,RoutedEventArgs e)
    {
        if(sampleData){sampleLink=BotUrl;return;}
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(BotUrl){UseShellExecute=true});
        }
        catch(Exception ex) when(ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Notice("Не удалось открыть Telegram. Найдите @izolate_bot в приложении или откройте ссылку в браузере.\n\n"+BotUrl);
        }
    }
    void Unlock(object sender, RoutedEventArgs e)
    {
        if (!Edit()) { Notice("Сначала останови TUN."); return; }
        if (Ask("Удалить все фильтры iZolate из Windows? Приложения смогут выходить напрямую. Схема останется сохранённой.")) try { Engine.Guard("clear"); Engine.Guard("offline"); plan.Offline.Clear(); Save(); tip.Text = "Фильтры iZolate удалены. Замки в схеме применятся при следующем запуске."; } catch (Exception ex) { Error(ex); }
    }
    Task Trial()
    {
        if (plan.MutedPrompts.Contains("trial")) return Task.CompletedTask;
        var w = Dialog("Проверь подключение", out var body);
        int seconds = 30; bool keep = false;
        var note = Note(""); body.Children.Add(note);
        body.Children.Add(Note("Проверь обычный интернет и нужное приложение. При остановке TUN замки останутся включены. Снять их можно в главном окне."));
        var mute = MuteBox();
        mute.Content = "Больше не показывать это окно";
        mute.ToolTip = "При следующих запусках не будет отсчёта и автоотключения через 30 секунд.";
        body.Children.Add(mute);
        var row = new DockPanel(); body.Children.Add(row);
        Put(row, Btn("Выключить", () => w.Close()));
        Put(row, Btn("Связь работает", () => { keep = true; w.Close(); }, true));
        void Update() => note.Text = "Автоматическая остановка TUN через " + seconds + " с";
        Update(); var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        timer.Tick += (s, e) => { seconds--; Update(); if (seconds <= 0 || !Engine.Running) w.Close(); };
        timer.Start(); try { w.ShowDialog(); } finally { timer.Stop(); if (!keep) Engine.Stop(plan); }
        if (keep && mute.IsChecked == true) RememberPrompt("trial");
        return Task.CompletedTask;
    }
    static FrameworkElement MakeIcon(AppRow r)
    {
        string iconPath=r.Path;
        if(!Path.IsPathRooted(iconPath))
        {
            if(iconPath=="Chrome.exe")iconPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),@"Google\Chrome\Application\chrome.exe");
            if(iconPath=="Discord.exe")
            {
                try{
                    var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@"AppData\Local\Discord");
                    iconPath=Directory.EnumerateDirectories(folder,"app-*").Select(p=>Path.Combine(p,"Discord.exe")).FirstOrDefault(File.Exists)??iconPath;
                }catch(IOException){}catch(UnauthorizedAccessException){}
            }
            if(iconPath=="Telegram.exe")iconPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),@"AppData\Roaming\Telegram Desktop\Telegram.exe");
        }
        var source = Desktop.Icon(iconPath);
        if (source != null) return new Image { Source = source, Width = 32, Height = 32, Margin = new Thickness(1, 0, 13, 0) };
        var name = Path.GetFileName(r.Path); var letter = T(name[..1].ToUpperInvariant(), 16, "#4055ED", true); letter.HorizontalAlignment = HorizontalAlignment.Center;
        return new Border { Child = letter, Background = B("#EAF0FF"), CornerRadius = new CornerRadius(8), Width = 32, Height = 32, Margin = new Thickness(1, 0, 13, 0) };
    }
    async void PingAll(object sender, RoutedEventArgs e) { await MeasureVpn(); }
    void NetworkCheck(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        var report = Engine.Inspect();
        var title = report.Clear ? "Проверка сети" : "Возможен конфликт";
        string info = report.Summary + FamilyReport() + "\n\nЛокально проверены службы, процессы, сетевые адаптеры, VPN Windows и системный прокси.";
        var live = Engine.Live;
        if (live?.Gate is not ZapGate gate || Engine.ActiveZapId is not string id)
        {
            var dlg = Dialog(title, out var box);
            box.Children.Add(Note(info));
            ConnectionDetails(box,live);
            if (Edit())
            {
                var zapBench = Btn("⚡ Подобрать лучший профиль Запрета…", () =>
                {
                    dlg.Close();
                    OpenZapBenchmark(chosen =>
                    {
                        var existingZap = plan.Nets.FirstOrDefault(n => n.Program != null);
                        if (existingZap != null)
                        {
                            int idx = plan.Nets.IndexOf(existingZap);
                            plan.Nets[idx] = ZapProfile.Read(chosen) with { Id = existingZap.Id };
                        }
                        else
                        {
                            plan.Nets.Add(ZapProfile.Read(chosen));
                        }
                        Save();
                        tip.Text = $"Профиль Запрета установлен: {chosen}";
                    });
                });
                zapBench.Margin = new Thickness(0, 6, 0, 12);
                box.Children.Add(zapBench);
            }
            var ok = Btn("Понятно", dlg.Close, true);
            ok.HorizontalAlignment = HorizontalAlignment.Right;
            box.Children.Add(ok);
            dlg.ShowDialog();
            return;
        }
        var w = Dialog(title, out var body);
        body.Children.Add(Note(info));
        ConnectionDetails(body,live);
        var counters = Note(gate.Summary()); body.Children.Add(counters);
        var result = Note("По кнопке ниже iZolate отправит HTTPS-запрос на www.youtube.com через активный профиль Запрета. Проверка не запускает видео и тоже учитывается в счётчиках.");
        body.Children.Add(result);
        bool available() => Engine.Live == live && Engine.ActiveZapId == id;
        var test = Btn("Проверить YouTube через Запрет", () => { }, true);
        test.Click += async (s, args) =>
        {
            if (!available()) return;
            test.IsEnabled = false; result.Text = "Проверяю соединение с YouTube…";
            try
            {
                var ms = await gate.ProbeYoutube();
                result.Text = $"YouTube ответил через Запрет за {ms} мс. Это проверка подключения, без воспроизведения видео. Если Chrome не работает, перезапусти его и проверь, растёт ли счётчик TCP при обновлении страницы.";
            }
            catch (IOException ex) { result.Text = ex.Message; }
            catch (TaskCanceledException) { result.Text = "YouTube не ответил за 9 секунд. Проверь счётчики и попробуй другой профиль."; }
            catch
            {
                result.Text = "Нет ответа от YouTube через Запрет. Проверь последнюю ошибку выше. Если другие сайты работают, попробуй другой профиль через «⋯» при выключенном туннеле.";
            }
            finally { test.IsEnabled = available(); }
        };
        body.Children.Add(test);
        var refresh = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        refresh.Tick += (s, args) =>
        {
            if (available()) counters.Text = gate.Summary();
            else { test.IsEnabled = false; result.Text = "Профиль отключён. Открой проверку заново после подключения."; refresh.Stop(); }
        };
        refresh.Start(); try { w.ShowDialog(); } finally { refresh.Stop(); }
    }
    async void StartClick(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        if (Engine.Started) { try { Engine.Stop(plan); } catch (Exception ex) { Error(ex); } Render(); tip.Text = "TUN выключен. Для изолированных EXE блокировки сохраняются."; return; }
        try { Engine.Inspect().RequireClear(); } catch (Exception ex) { Error(ex); return; }
        if (plan.Nets.Count == 0) { Notice("Сначала добавь сеть."); return; }
        if (!Engine.Admin) { Notice("Для запуска TUN открой iZolate от имени администратора. Схема сохранена."); return; }
        var native = plan.Nets.Where(x => x.Program != null && plan.Routes.Values.Any(l => l.Id == x.Id)).ToList();
        if (native.Count > 1) { Notice("Можно включить только один профиль Zapret 2."); return; }
        if (native.Count == 1 && !ConfirmZap(native[0])) return;
        if (plan.RejectUnknown && !Ask("Включено отклонение трафика TUN без правила. Системные службы и DNS могут потерять связь. Убедись, что есть локальный доступ к этому ПК.", "Ограничение трафика", "Продолжить")) return;
        if (!Ask("iZolate изменит маршруты всей системы. Другой VPN может отключиться. Сохрани работу и не продолжай, если связь критична.\n\nНабор фильтров будет заменён. Заблокированных EXE: " + plan.Locked.Length + ". Блокировки остаются после выхода. Замок защищает только явно выбранные EXE. Для дочерних процессов и общего DNS он не применяется. Для ранее открытых соединений может потребоваться переподключение приложения." + (plan.MutedPrompts.Contains("trial") ? "" : "\n\nБез подтверждения через 30 секунд туннель отключится."), "Включить туннель?", "Включить", "tun:families:" + plan.AutoChildren + ":" + string.Join("|", plan.Locked.OrderBy(path => path, StringComparer.OrdinalIgnoreCase)))) return;
        busy = true; selected = null; Render();
        try { await Engine.Start(plan); await Trial(); } catch (Exception ex) { Error(ex); } finally { busy = false; Render(); }
    }
}
class Entry
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("--check-network"))
        {
            var report = Preflight.Inspect(); Console.WriteLine(report.Summary); return report.Clear ? 0 : 2;
        }
        if (args.Contains("--shelltest")) return Board.ShellTest();
        if (args.Contains("--selftest")) return Tests.Run();
        var app = new Application();
        try
        {
            if (!Engine.Admin)
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "iZolate.exe")) { UseShellExecute = true, Verb = "runas", Arguments=args.Contains("--recover")?"--recover":"" });
                return 0;
            }
            if(args.Contains("--recover"))return Recovery.Run();
            using var single = new Mutex(true, @"Local\iZolateBoard", out var first);
            using var wake = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\iZolateRestore");
            if (!first) { wake.Set(); return 0; }
            var board = new Board();
            var listener = ThreadPool.RegisterWaitForSingleObject(wake, (s, expired) => board.Dispatcher.BeginInvoke(new Action(board.Restore)), null, Timeout.Infinite, false);
            try { return app.Run(board); } finally { listener.Unregister(null); }
        }
        catch (Exception ex) { Board.StartupFailure(ex.Message); return 1; }
    }
}