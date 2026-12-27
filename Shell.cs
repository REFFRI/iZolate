using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Forms = System.Windows.Forms;
using Drawing = System.Drawing;

public partial class Board
{
    Forms.NotifyIcon? tray;
    Drawing.Icon? trayIcon;
    Forms.ContextMenuStrip? trayMenu;
    bool exiting;
    void MinimizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaximizeWindow(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void HideWindow(object sender, RoutedEventArgs e) => Close();
    public void Restore()
    {
        if (exiting) return;
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        var active = OwnedWindows.Cast<Window>().FirstOrDefault(w => w.IsVisible) ?? this;
        if (!sampleData) active.Activate();
        if (!busy && active == this) { Reload();CheckOnResume(); }
    }
    void ExitTray()
    {
        if (exiting) return;
        if (busy || OwnedWindows.Cast<Window>().Any(w => w.IsVisible)) { Restore(); return; }
        if (Engine.Started)
        {
            Restore();
            if (!Ask("Туннель и встроенный Запрет остановятся. Приложения с замком останутся без доступа к сети.", "Выйти из iZolate?", "Выйти", "exit")) return;
        }
        exiting = true; Close();
    }
    void TrayTheme()
    {
        if (trayMenu == null) return;
        trayMenu.BackColor = dark ? Drawing.Color.FromArgb(18, 18, 18) : Drawing.Color.White;
        trayMenu.ForeColor = dark ? Drawing.Color.White : Drawing.Color.Black;
        trayMenu.Renderer = new MenuPaint(dark);
    }
    sealed class MenuPaint : Forms.ToolStripProfessionalRenderer
    {
        readonly bool shade;
        public MenuPaint(bool night) { shade = night; RoundedEdges = false; }
        protected override void OnRenderMenuItemBackground(Forms.ToolStripItemRenderEventArgs e)
        {
            var fill = e.Item.Selected ? (shade ? Drawing.Color.FromArgb(55, 55, 55) : Drawing.Color.Gainsboro) : e.ToolStrip?.BackColor ?? Drawing.Color.Transparent;
            using var brush = new Drawing.SolidBrush(fill);
            e.Graphics.FillRectangle(brush, 0, 0, e.Item.Width, e.Item.Height);
        }
        protected override void OnRenderToolStripBackground(Forms.ToolStripRenderEventArgs e) => e.Graphics.Clear(e.ToolStrip?.BackColor ?? Drawing.Color.Transparent);
    }
    void InstallShell()
    {
        var lastState=WindowState;
        StateChanged += (s, e) =>
        {
            bool big = WindowState == WindowState.Maximized;
            if(WindowState!=WindowState.Minimized && (lastState==WindowState.Minimized || big))CheckOnResume();
            lastState=WindowState;
            frame.Margin = big ? SystemParameters.WindowResizeBorderThickness : new Thickness(0);
            maximize.Content = big ? "\uE923" : "\uE922"; maximize.ToolTip = big ? "Восстановить" : "Развернуть";
        };
        Loaded += (s, e) =>
        {
            if (tray != null) return;
            trayIcon = Drawing.Icon.ExtractAssociatedIcon(Path.Combine(AppContext.BaseDirectory, "iZolate.exe")) ?? (Drawing.Icon)Drawing.SystemIcons.Application.Clone();
            trayMenu = new Forms.ContextMenuStrip { ShowImageMargin = false, ShowCheckMargin = false, Opacity = 0.94 };
            trayMenu.Items.Add("Открыть iZolate", null, (s, e) => Dispatcher.BeginInvoke(new Action(Restore)));
            trayMenu.Items.Add("Выйти", null, (s, e) => Dispatcher.BeginInvoke(new Action(ExitTray)));
            TrayTheme();
            tray = new Forms.NotifyIcon { Icon = trayIcon, Text = "iZolate", ContextMenuStrip = trayMenu, Visible = true };
            SetMark(); tray.MouseClick += (s, e) => { if (e.Button == Forms.MouseButtons.Left) Dispatcher.BeginInvoke(new Action(Restore)); };
        };
        Application.Current.SessionEnding += (s, e) => exiting = true;
        Closing += (s, e) =>
        {
            if (!exiting && tray != null) { e.Cancel = true; Hide(); return; }
            if (Engine.Started) try { Engine.Stop(plan); } catch (Exception ex) { if (IsVisible) Notice(ex.Message, "Остановка iZolate"); }
        };
        Closed += (s, e) => { if (tray != null) { tray.Visible = false; tray.Dispose(); } trayMenu?.Dispose(); trayIcon?.Dispose(); };
    }
    int openDialogs;
    void SetBackdropBlur(bool active)
    {
        frame.Effect = active ? new System.Windows.Media.Effects.BlurEffect { Radius = 8, KernelType = System.Windows.Media.Effects.KernelType.Gaussian } : null;
        SyncClock(); dimmer.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
    }
    Window Dialog(string title, out StackPanel body)
    {
        body = new StackPanel { Margin = new Thickness(25, 18, 25, 24) };
        var host = new Border { CornerRadius = new CornerRadius(17), BorderBrush = (Brush)FindResource("MenuLine"), BorderThickness = new Thickness(1), Background = (Brush)FindResource("Glass"), Child = new ScrollViewer { Content = body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, MaxHeight = SystemParameters.WorkArea.Height - 80 } };
        var w = new Window { Owner = IsLoaded ? this : null, Title = "iZolate", Content = host, Width = 510, SizeToContent = SizeToContent.Height, WindowStartupLocation = IsLoaded ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen, WindowStyle = WindowStyle.None, ShowInTaskbar = false, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true, Background = Brushes.Transparent, Foreground = B("#19253A"), FontFamily = FontFamily, FontSize = 14 };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 13) };
        var close = Btn("\uE8BB", w.Close); close.Style = (Style)FindResource("CaptionButton"); close.Width = 32; close.ToolTip = "Закрыть";
        Put(head, close, Dock.Right);
        var h = T(title, 21, bold: true); h.MouseLeftButtonDown += (s, e) => { if (e.ButtonState == MouseButtonState.Pressed) w.DragMove(); };
        Put(head, h); body.Children.Add(head);
        w.KeyDown += (s, e) => { if (e.Key == Key.Escape) { e.Handled = true; w.Close(); } };
        bool blurred = false;
        void SyncBlur(bool want)
        {
            if (want == blurred) return;
            blurred = want;
            if (want) { if (++openDialogs == 1) SetBackdropBlur(true); }
            else if (--openDialogs <= 0) { openDialogs = 0; SetBackdropBlur(false); }
        }
        w.IsVisibleChanged += (_, _) => SyncBlur(w.IsVisible);
        w.Closed += (_, _) => SyncBlur(false);
        return w;
    }
    void Error(Exception ex) => Prompt("Не удалось выполнить действие", ex.Message, null, null);
    void Notice(string text, string title = "iZolate") => Prompt(title, text, null, title == "iZolate" ? "note:" + text : null);
    bool Ask(string text, string title = "Подтверждение", string action = "Продолжить", string? key = null) => Prompt(title, text, action, key);
    static CheckBox MuteBox() => new() { Content = "Больше не показывать", Margin = new Thickness(0, 3, 0, 18) };
    void RememberPrompt(string key)
    {
        if (!plan.MutedPrompts.Add(key) || sampleData) return;
        try { plan.Save(); } catch (Exception ex) { plan.MutedPrompts.Remove(key); Error(ex); }
    }
    bool Prompt(string title, string text, string? action, string? key)
    {
        if (key != null && plan.MutedPrompts.Contains(key))
        {
            if (action == null) tip.Text = text;
            return true;
        }
        var w = Dialog(title, out var body);
        var note = Note(text); note.Margin = new Thickness(0, 0, 0, 21); note.FontSize = 14; note.LineHeight = 21; note.Foreground = B("#19253A"); body.Children.Add(note);
        var mute = MuteBox(); if (key != null) body.Children.Add(mute);
        var buttons = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, Orientation = Orientation.Horizontal };
        bool accept = false;
        if (action != null) buttons.Children.Add(Btn("Отмена", w.Close));
        var confirm = Btn(action ?? "Понятно", () => { accept = true; w.Close(); }, true);
        confirm.IsDefault = action == null; buttons.Children.Add(confirm); body.Children.Add(buttons); w.ShowDialog();
        if (accept && key != null && mute.IsChecked == true) RememberPrompt(key);
        return accept;
    }
    public static void StartupFailure(string message)
    {
        var w = new Window { Width = 460, SizeToContent = SizeToContent.Height, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.CenterScreen, AllowsTransparency = true, Background = Brushes.Transparent, Foreground = Brushes.White };
        var stack = new StackPanel { Margin = new Thickness(24) };
        stack.Children.Add(new TextBlock { Text = "Не удалось открыть iZolate", FontSize = 19, FontWeight = FontWeights.SemiBold });
        stack.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 15, 0, 18) });
        stack.Children.Add(Btn("Закрыть", w.Close)); w.Content = new Border { Child = stack, Background = new SolidColorBrush(Color.FromArgb(235, 12, 12, 12)), CornerRadius = new CornerRadius(15) }; w.ShowDialog();
    }
}
