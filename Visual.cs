using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Shapes;
using Wire = System.Windows.Shapes.Path;
public partial class Board
{
    static bool dark;
    readonly HashSet<string> expanded = new(StringComparer.OrdinalIgnoreCase);
    static string Palette(string x) => !dark ? x : x switch
    {
        "#F4F6FA" or "#F5F7FB" => "#000000",
        "#FFFFFF" => "#101010",
        "#DFE5EF" => "#2C2C2C",
        "#19253A" => "#F5F5F5",
        "#EFF2FF" or "#EAF0FF" or "#E6EBF3" => "#202020",
        "#4055ED" => "#8195FF",
        "#008979" => "#50DCBE",
        "#AD5B1D" => "#F6B878",
        "#8951CE" => "#C3A4FF",
        "#BD407B" => "#FF93CB",
        "#2175AA" => "#6DCFFF",
        _ => "#A6A6A6"
    };
    void Theme()
    {
        dark = plan.Dark; TrayTheme(); SetMark(); Background = B("#F4F6FA"); Foreground = B("#19253A");
        Resources["Ink"] = Foreground; Resources["Line"] = B("#DFE5EF"); Resources["CardBg"] = B("#FFFFFF");
        Resources["Solid"] = dark ? Brushes.White : B("#4055ED"); Resources["OnSolid"] = dark ? Brushes.Black : Brushes.White;
        Resources["Muted"] = B("#66748A");
        Resources["Glass"] = new SolidColorBrush(dark ? Color.FromArgb(235, 17, 17, 17) : Color.FromArgb(237, 255, 255, 255));
        Resources["MenuLine"] = new SolidColorBrush(dark ? Color.FromRgb(62, 62, 62) : Color.FromRgb(206, 211, 219));
        hint.Foreground = tip.Foreground = count.Foreground = B("#66748A");
    }
    void Settings(object sender, RoutedEventArgs e)
    {
        var w = Dialog("Настройки · v" + Updater.CurrentVersion, out var body);

        var theme = new CheckBox { Content = "Чёрная тема OLED", IsChecked = plan.Dark, Margin = new Thickness(0, 8, 0, 14) };
        var animation = new CheckBox { Content = "Анимация проводов", IsChecked = plan.Animate, Margin = new Thickness(0, 0, 0, 14) };
        var autoUpd = new CheckBox { Content = "Автообновление при запуске и в фоне", IsChecked = plan.AutoUpdate, Margin = new Thickness(0, 0, 0, 12) };
        body.Children.Add(theme); body.Children.Add(animation);
        var strict = new CheckBox { Content = "Отклонять трафик TUN без правила", IsChecked = plan.RejectUnknown, IsEnabled = Edit(), Margin = new Thickness(0,0,0,2) };
        body.Children.Add(strict);
        body.Children.Add(Note("Может отключить фоновые службы и DNS. Известные окна с маршрутом «Провайдер» сохранят доступ. Нужен перезапуск TUN."));
         body.Children.Add(autoUpd);

        var updRow = new DockPanel { Margin = new Thickness(0, 0, 0, 18) };
        var updNote = T("Версия " + Updater.CurrentVersion + " · сервер usecommunity.world", 12.5, "#66748A");
        var updBtn = Btn("Проверить обновления", async () =>
        {
            plan.AutoUpdate = autoUpd.IsChecked == true;
            plan.Save();
            w.Close();
            await CheckUpdatesInteractiveAsync();
        });
        updBtn.Padding = new Thickness(12, 6, 12, 6);
        Put(updRow, updBtn, Dock.Right);
        Put(updRow, updNote);
        body.Children.Add(updRow);

        var families = new CheckBox { Content = "Подключать дочерние процессы приложения", IsChecked = plan.AutoChildren, IsEnabled = Edit() };
        body.Children.Add(families);
        body.Children.Add(Note("Включая WebView2 и помощников из других папок. Отдельные правила важнее. Замки не наследуются." + (Edit() ? "" : " Для изменения выключи туннель.")));

        var extraRow = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var subsBtn = Btn("VPN-подписки (" + plan.Subscriptions.Count + ")", () => { w.Close(); ManageSubscriptionsDialog(); });
        subsBtn.Margin = new Thickness(0);
        Put(extraRow, subsBtn, Dock.Left);
        if (plan.AppHistory.Count > 0)
        {
            var clearHist = Btn("Очистить историю (" + plan.AppHistory.Count + ")", () =>
            {
                plan.AppHistory.Clear();
                Save();
                w.Close();
                tip.Text = "История ранее открытых приложений очищена.";
            });
            Put(extraRow, clearHist, Dock.Right);
        }
        body.Children.Add(extraRow);
        var poolButton=Btn("Автовыбор VPN",()=>{w.Close();PoolDialog();});
        poolButton.Margin=new Thickness(0,0,0,14);
        body.Children.Add(poolButton);

        var applyVisibility = VisibilitySettings(body);
        var apply = Btn("Применить", () =>
        {
            applyVisibility();
            if (Edit()) { plan.RejectUnknown = strict.IsChecked == true; plan.AutoChildren = families.IsChecked == true; if (!plan.AutoChildren) { plan.Children.Clear(); plan.LastOwners.Clear(); } }
            var checkNow=!plan.AutoUpdate&&autoUpd.IsChecked==true;
            plan.AutoUpdate = autoUpd.IsChecked == true;
            if(checkNow) _=CheckAndAutoUpdateAsync(startup: false);
            plan.Dark = theme.IsChecked == true; plan.ThemeSelected = true; plan.Animate = animation.IsChecked == true;
            Theme(); SetupRail(); Save(); w.Close(); _ = ScanFamilies();
        }, true);
        apply.Margin = new Thickness(0, 20, 0, 0);
        body.Children.Add(apply);
        w.ShowDialog();
    }
    readonly Dictionary<Border, string> targets = new();
    Point origin;
    string? dragId;
    Border? hover, reverse;
    readonly Wire cable = new() { StrokeThickness = 4, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly Wire halo = new() { StrokeThickness = 11, Opacity = .22 };
    readonly Ellipse plug = new() { Width = 16, Height = 16, StrokeThickness = 3, Stroke = Brushes.White };
    void ConnectInput()
    {
        surface.Background = Brushes.Transparent;
        surface.PreviewMouseLeftButtonDown += (s, e) =>
        {
            if (!RouteEdit()) return;
            var pos = e.GetPosition(surface);
            reverse = inputs.Select(i => i.box).FirstOrDefault(card => (card.TranslatePoint(new Point(0, 38), surface) - pos).Length <= 15);
            if (reverse != null)
            {
                var linked=inputs.First(i=>i.box==reverse).id;
                BeginDrag(reverse, linked=="#off" ? "" : linked);
            }
            else foreach (var (id, box) in outputs)
                {
                    var a = box.TranslatePoint(new Point(box.ActualWidth, 38), surface);
                    bool port = (a - pos).Length <= 16;
                    if (!port && (!box.IsMouseOver || pos.X > a.X - (plan.Nets.Any(n => n.Id == id && n.Program != null) ? 77 : 49) && id != "")) continue;
                    if (!port && pos.X < a.X - box.ActualWidth + 56 && plan.Nets.Any(n => n.Id == id && n.Program == null)) continue;
                    BeginDrag(box, id); break;
                }
            void BeginDrag(Border source, string id)
            {
                origin = pos; dragId = id;
                if (!surface.CaptureMouse()) { dragId = null; return; }
                e.Handled = true;
                cable.Stroke = halo.Stroke = plug.Fill = B(ColorOf(id));
                cable.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                cable.StrokeDashArray = plan.Animate ? new DoubleCollection { 4, 1.8 } : null;
                if (plan.Animate) cable.BeginAnimation(Shape.StrokeDashOffsetProperty, new DoubleAnimation(0, -5.8, TimeSpan.FromSeconds(.42)) { RepeatBehavior = RepeatBehavior.Forever });
                Draw(); MoveWire(pos);
            }
        };
        surface.PreviewMouseMove += (s, e) => { if (dragId != null) MoveWire(e.GetPosition(surface)); };
        surface.PreviewMouseLeftButtonUp += (s, e) =>
        {
            if (dragId == null) return;
            var p = e.GetPosition(surface); MoveWire(p); var id = dragId;
            var path = hover == null ? null : reverse == null ? targets[hover] : targets[reverse];
            if (hover != null && reverse != null) id = outputs.First(pair => pair.Value == hover).Key;
            bool backwards = reverse != null; string? detached = backwards ? targets[reverse!] : null; CancelDrag(); e.Handled = true;
            if (path != null) Assign(path, id);
            else if (backwards && (origin - p).Length > 35 && p.X > left.ActualWidth && p.X < right.TranslatePoint(new Point(0, 0), surface).X) Disconnect(detached!, true);
            else if (!backwards && (origin - p).Length < 7) { selected = selected == id ? null : id; Render(); }
        };
        surface.LostMouseCapture += (s, e) => { if (dragId != null) CancelDrag(); };
    }
    void CancelDrag()
    {
        dragId = null; reverse = null; cable.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
        if (hover != null) hover.BorderBrush = B("#DFE5EF"); hover = null;
        if (surface.IsMouseCaptured) surface.ReleaseMouseCapture(); Draw();
    }
    void DrawDrag() { if (dragId != null) { wires.Children.Add(halo); wires.Children.Add(cable); wires.Children.Add(plug); } }
    void MoveWire(Point b)
    {
        if (dragId == null || !outputs.TryGetValue(dragId, out var box)) return;
        var a = box.TranslatePoint(new Point(box.ActualWidth, 38), wires);
        if (hover != null) hover.BorderBrush = B("#DFE5EF"); hover = null;
        if (reverse != null) a = reverse.TranslatePoint(new Point(0, 38), wires);
        IEnumerable<Border> candidates = reverse == null ? targets.Keys : outputs.Values;
        foreach (var item in candidates)
        {
            var p = item.TranslatePoint(new Point(), wires);
            if (new Rect(p.X - 15, p.Y, item.ActualWidth + 30, item.ActualHeight).Contains(b))
            {
                hover = item; item.BorderBrush = cable.Stroke; b = new Point(p.X + (reverse == null ? 0 : item.ActualWidth), p.Y + 38); break;
            }
        }
        if (reverse != null) (a, b) = (b, a); var f = new PathFigure { StartPoint = a }; f.Segments.Add(new BezierSegment(new Point(a.X + 72, a.Y), new Point(b.X - 72, b.Y), b, true));
        halo.Data = cable.Data = new PathGeometry(new[] { f }); var end = reverse == null ? b : a; Canvas.SetLeft(plug, end.X - 8); Canvas.SetTop(plug, end.Y - 8);
    }
    bool ConfirmZap(Network n) => Ask($"Запустить Zapret 2 от Flowseal {ZapProfile.Version} с профилем {n.Program!.Preset}?\n\nЗапускается winws2.exe с правами администратора. Фильтр ограничен портами отдельного прокси. Запуск без ограничения запрещён.", "Запустить Запрет?", "Запустить", "zap:" + ZapProfile.Version + ":" + n.Program.Preset);
}
