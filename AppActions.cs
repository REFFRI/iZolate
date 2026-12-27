using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

public partial class Board
{
    Button AppActions(Border card, string path, Link link, bool offline, bool isHistoryOnly = false)
    {
        var menu = new ContextMenu { Style = (Style)FindResource(typeof(ContextMenu)) };
        var more = new Button { Content = "⋯" };
        more.FontSize = 21;
        more.Width = more.Height = 34;
        more.Padding = new Thickness(0, 0, 0, 3);
        more.Margin = new Thickness(10, 0, 0, 0);
        more.VerticalAlignment = VerticalAlignment.Center;
        more.IsEnabled = !busy;
        more.ToolTip = "Действия · " + Path.GetFileName(path);
        System.Windows.Automation.AutomationProperties.SetName(more, (string)more.ToolTip);
        void Item(string glyph, string title, string description, Action action, bool enabled = true)
        {
            var icon = new TextBlock { Text = glyph, FontSize = 15, FontFamily = new FontFamily("Segoe MDL2 Assets"), VerticalAlignment = VerticalAlignment.Center };
            var item = new MenuItem { Style = (Style)FindResource(typeof(MenuItem)), Icon = icon, Header = title, ToolTip = description, IsEnabled = enabled && !busy };
            ToolTipService.SetShowOnDisabled(item, true);
            item.Click += (_, e) => { e.Handled = true; if (!busy) action(); };
            menu.Items.Add(item);
        }
        var lockHint = offline ? "Сначала верни доступ к сети." : link.Id == "" ? "Сначала подключи приложение к VPN или Запрету." :
            !Edit() ? "Для изменения замка выключи туннель." : "Блокировать доступ вне туннеля. Применяется при следующем включении.";
        Item(link.Locked ? "\uE785" : "\uE72E", link.Locked ? "Снять замок" : "Включить замок", lockHint,
            () => { if (Edit()) Lock(path, link); }, !offline && link.Id != "" && Edit());
        Item(offline ? "\uE710" : "\uE738", offline ? "Вернуть доступ к сети" : "Отключить от сети",
            offline ? "Отменить отдельную блокировку этого EXE." : "Закрыть доступ к сети для всех окон этого EXE.",
            () => Disconnect(path, !offline, fromMenu: true));
        Item("\uED1A", "Скрыть приложение", "Все окна этого EXE исчезнут из списка. Сетевые правила сохранятся.",
            () => HideApp(path));
        if (isHistoryOnly && link.Id == "" && !offline)
        {
            Item("\uE74D", "Убрать из истории", "Удалить закрытое приложение из истории ранее открытых.",
                () => { plan.AppHistory.Remove(path); Save(); });
        }
        if (SiteRule.Browser(path) || plan.Sites.ContainsKey(path))
            Item("\uE774","Правила сайтов","Настроить исключения для браузера.",()=>EditSites(path));
        if(plan.Nets.Any(n=>n.Id==link.Id && IsVpn(n)))
            Item("\uE895",plan.Automatic.Contains(path)?"Отключить автовыбор":"Включить автовыбор","Выбирать из резервных VPN.",()=>ToggleAuto(path),Edit());
        if(plan.Separate.Contains(path))
            Item("\uE8AB","Наследовать сеть","Снять явное правило прямого выхода.",()=>{plan.Separate.Remove(path);Save();_=ScanFamilies();},Edit());
        if(!sampleData && !File.Exists(path) && !offline)
            Item("\uE8E5","Указать новый путь","Найти EXE после обновления.",()=>Rebind(path),Edit());
        more.Click += (_, e) => { e.Handled = true; menu.PlacementTarget = more; menu.Placement = PlacementMode.Bottom; menu.HorizontalOffset = more.ActualWidth - 228; menu.IsOpen = true; };
        menu.Closed += (_, _) => { menu.ClearValue(ContextMenu.PlacementTargetProperty); menu.ClearValue(ContextMenu.PlacementProperty); menu.ClearValue(ContextMenu.HorizontalOffsetProperty); };
        card.ContextMenu = menu;
        return more;
    }

    void HideApp(string path)
    {
        plan.HiddenApps.Add(path);
        expanded.Remove(path);
        selected = null;
        Save();
        tip.Text = Path.GetFileName(path) + " скрыто. Правила сохранены. Нажми «Скрытые» внизу справа.";
    }

    void ShowHidden(object sender,RoutedEventArgs e)
    {
        if(busy)return;
        var w=Dialog("Скрытые приложения",out var body);
        var list=new StackPanel();
        body.Children.Add(new ScrollViewer{Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=320});
        void Reveal(string[] paths)
        {
            foreach(var path in paths){plan.HiddenApps.Remove(path);manual.Add(path);}
            search.Clear();UpdateRows(true);Save();
            if(plan.HiddenApps.Count==0)w.Close();else Refresh();
        }
        void Refresh()
        {
            list.Children.Clear();
            foreach(var file in plan.HiddenApps.OrderBy(x=>Path.GetFileName(x),StringComparer.OrdinalIgnoreCase))
            {
                var row=new DockPanel{Margin=new Thickness(0,3,5,7)};
                Put(row,Btn("Показать",()=>Reveal(new[]{file})),Dock.Right);
                Put(row,MakeIcon(new AppRow(file,"",default,0)));
                var state=plan.Offline.Contains(file)?"Без сети":NetworkName(plan.Routes.GetValueOrDefault(file)?.Id??"");
                var label=Caption(Path.GetFileName(file),state);label.ToolTip=file;Put(row,label);
                list.Children.Add(row);
            }
        }
        Refresh();
        if(plan.HiddenApps.Count>1)body.Children.Add(Btn("Показать все",()=>Reveal(plan.HiddenApps.ToArray()),true));
        w.ShowDialog();
    }
    Action VisibilitySettings(StackPanel body)
    {
        var hidden = plan.HiddenApps.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var title = T("", 15, bold: true);
        body.Children.Add(title);
        var list = new StackPanel();
        var view = new ScrollViewer { Content = list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = 185, Margin = new Thickness(0, 5, 0, 0) };
        body.Children.Add(view);
        var restore = new Button { Content = "Показать все" };
        restore.Click += (_, _) => { hidden.Clear(); Refresh(); };
        restore.Margin = new Thickness(0, 7, 0, 0);
        body.Children.Add(restore);
        void Refresh()
        {
            title.Text = "Скрытые приложения  ·  " + hidden.Count;
            restore.Visibility = hidden.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            view.Visibility = hidden.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            list.Children.Clear();
            foreach (var file in hidden.OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase))
            {
                var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
                var reveal = Btn("Показать", () => { hidden.Remove(file); Refresh(); });
                reveal.Padding = new Thickness(12, 6, 12, 6);
                Put(row, reveal, Dock.Right);
                var state = plan.Offline.Contains(file) ? "Без сети" : plan.Routes.TryGetValue(file, out var link) ?
                    plan.Nets.Find(n => n.Id == link.Id)?.Title + (link.Locked ? " · замок" : "") : "Напрямую";
                var caption = Caption(Path.GetFileName(file), state);
                caption.ToolTip = file;
                Put(row, caption);
                list.Children.Add(row);
            }
        }
        Refresh();
        var reset = new CheckBox
        {
            Content = "Снова показывать скрытые предупреждения",
            Margin = new Thickness(0, 17, 0, 0),
            Visibility = plan.MutedPrompts.Count > 0 ? Visibility.Visible : Visibility.Collapsed
        };
        body.Children.Add(reset);
        return () => { plan.HiddenApps = hidden; if (reset.IsChecked == true) plan.MutedPrompts.Clear(); };
    }
}
