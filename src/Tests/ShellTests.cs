using System;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Media;
using System.Linq;

public partial class Board
{
    void CheckColumns()
    {
        if(inputs.Count==0||outputs.Count==0)return;
        var appX=appsLabel.TranslatePoint(new Point(),surface).X;
        var cardX=inputs[0].box.TranslatePoint(new Point(),surface).X;
        var addX=addNet.TranslatePoint(new Point(addNet.ActualWidth,0),surface).X;
        var net=outputs.Values.First();
        var netX=net.TranslatePoint(new Point(net.ActualWidth,0),surface).X;
        if(Math.Abs(appX-cardX)>1.1 || Math.Abs(addX-netX)>1.1)
            throw new Exception($"Header alignment {appX}/{cardX} and {addX}/{netX}");
    }
    void TestActions()
    {
        if(tray?.Icon==null||Icon==null)throw new Exception("Graphite");
        TestSubscriptionTrigger();
        plan.MutedPrompts.Add("trial");
        if (!Trial().IsCompletedSuccessfully) throw new Exception("Muted startup timer");
        plan.MutedPrompts.Remove("trial");
        const string file = "TestBrowser.exe";
        plan.Nets.Add(new Network("vpn", "Образец", "Hysteria 2", "{}"));
        plan.Nets.Add(ZapProfile.Read("general.bat"));
        plan.Nets.Add(new Network("proxy", "SOCKS", "socks", "{}"));
        plan.Routes[file] = new Link("vpn", false);
        rows.Add(new AppRow(file, "Test 1", default, 1));
        rows.Add(new AppRow(file.ToLowerInvariant(), "Test 2", default, 2));
        var helperRow=new AppRow("Helper.exe","Worker",default,3);
        plan.Children[helperRow.Path]=file;
        rows.Add(helperRow); Render();
        if(inputs.Count!=1 || targets.Values.Single()!=file)throw new Exception("Collapsed family");
        expanded.Add(file); Render();
        if(!targets.Values.Contains(helperRow.Path))throw new Exception("Family expansion");
        all=true; Render();
        if(inputs.Count!=2)throw new Exception("Separate processes");
        all=false; expanded.Clear(); rows.Remove(helperRow); plan.Children.Clear();
        Render();
        if(navigation.Children.Count!=3||tools.Children.Count!=2)throw new Exception("Sidebar");
        RefreshSubscriptionsClick(this,new RoutedEventArgs());
        if(!tip.Text.Contains("Нет сохранённых"))throw new Exception("Empty subscription handling");
        plan.Sites[file]=new SiteRule(1,new[]{"example.org"},false);
        foreach(var size in new[]{(1060,560),(1330,820)})
        {
            Width=size.Item1;Height=size.Item2;UpdateLayout();
            ((Button)navigation.Children[2]).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            UpdateLayout();
            if(page!=2 || !vpnOffer.IsVisible || ruleBar.IsVisible || pageScroll.IsVisible || surface.IsVisible || pageFooter.IsVisible ||
               !telegramButton.IsVisible || vpnMark.Source==null || sampleLink!=null)throw new Exception("VPN tab visibility");
            var leftTop=telegramButton.TranslatePoint(new Point(),this);
            var bottom=telegramButton.TranslatePoint(new Point(telegramButton.ActualWidth,telegramButton.ActualHeight),this);
            if(leftTop.X<0||leftTop.Y<0||bottom.X>ActualWidth||bottom.Y>ActualHeight)throw new Exception("VPN tab clipping");
            telegramButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if(sampleLink!="https://t.me/izolate_bot")throw new Exception("Wrong Telegram URL");
            sampleLink=null;Navigate(0);UpdateLayout();
            if(vpnOffer.IsVisible || !surface.IsVisible || !pageFooter.IsVisible)throw new Exception("VPN tab return");
        }
        foreach(int i in new[]{1,0})
        {
            Navigate(i);UpdateLayout();Draw();
            if(i==1)
            {
                if(ruleSources.Children.Count!=1 || browserPath!=file || domainBox==null)throw new Exception("Browser selection");
                if(rulePulses.Count!=2)throw new Exception("Browser wires");
                domainBox.Text="https://test.example/path";
                var add=pageBody.Children.OfType<DockPanel>().SelectMany(d=>d.Children.OfType<Button>()).First(b=>b.Content.ToString()=="＋ Добавить");
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(!plan.Sites[file].Domains.Contains("test.example"))throw new Exception("Add domain");
                var remove=pageBody.Children.OfType<Border>().Select(b=>b.Child).OfType<DockPanel>().Last().Children.OfType<Button>().Single();
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                if(plan.Sites[file].Domains.Length!=1)throw new Exception("Remove domain");
                plan.Routes[file]=new Link("vpn",true);Render();
                if(domainBox!.IsEnabled)throw new Exception("Locked browser");
                plan.Routes[file]=new Link("vpn",false);
                plan.Offline.Add(file);Render();
                if(rulePulses.Count!=0 || domainBox!.IsEnabled)throw new Exception("Offline browser");
                plan.Offline.Clear();plan.Sites.Clear();Render();
            }
            if(i!=0 && (pageBody.Children.Count<1 || pageScroll.Visibility!=Visibility.Visible))throw new Exception("Navigation "+i);
        }
        if(pulses.Count!=1)throw new Exception("Pulse count "+pulses.Count);
        UpdateLayout();var p=pulses[0];var prev=p.Blob;
        Highlight();if(pulses[0].Blob!=prev)throw new Exception("Hover redraw");
        for(int frame=0;frame<180;frame++)Flow(frame/60d);
        if(!wires.IsArrangeValid || !wires.IsMeasureValid)throw new Exception("Motion invalidated layout");
        foreach (int rise in new[] { -446, -172, 0, 86, 446 })
        {
            var curve = new Cable(new Point(17,480),new Point(167,480+rise));
            var geometry = curve.Geometry();
            var pen = new Pen(Brushes.White,1.5);
            AddPulse(curve,Brushes.Aquamarine,rise>=0);
            var pulse=pulses[^1];
            UpdateLayout();
            for(int frame=0; frame<181; frame++)
            {
                double fraction=(frame+.5)/181d;
                Flow(2.65*(1+fraction/1.24-pulse.Phase));
                Point actual=pulse.Blob.TranslatePoint(new Point(pulse.Blob.ActualWidth/2,pulse.Blob.ActualHeight/2),wires);
                var expected=curve.At(Cable.Parameter(pulse.Distances,fraction));
                if((actual-expected).Length>.001 || !geometry.StrokeContains(pen,actual,.01,ToleranceType.Absolute))
                    throw new Exception($"Off wire at {rise}, {frame}: {actual}");
            }
            pulses.Remove(pulse); wires.Children.Remove(pulse.Blob);
        }
        plan.Animate=false;Draw();if(pulses.Count!=0)throw new Exception("Motion off");
        plan.Animate=true;
        foreach(int width in new[]{1060,1160,1240,1330})
        {
            Width=width;UpdateLayout();RailLayout();UpdateLayout();Draw();
            if(width==1060 && brand.Visibility!=Visibility.Collapsed || search.ActualWidth<50)
                throw new Exception("Compact rail "+search.ActualWidth);
            CheckColumns();
        }
        newWirePath=file;newWireId="vpn";newWireStart=ClockSeconds;Draw();
        if(links.Single().wire.OpacityMask==null || !links.Single().wire.HasAnimatedProperties || !outputs["vpn"].RenderTransform.HasAnimatedProperties ||
           !inputs.Single().box.RenderTransform.HasAnimatedProperties)throw new Exception("Connection feedback");
        newWirePath=null;lastNudge=null;
        Draw();
        if (providerHost.Child != outputs[""] || nets.Children.Contains(outputs[""])) throw new Exception("Provider must be in bottom dock");
        if (measurements.Count != 1 || !measurements.ContainsKey("vpn") || PingInterval.TotalMinutes != 2 || status.Text.Contains("мс")) throw new Exception("Ping display");
        plan.AppHistory[@"C:\Fake\ClosedGame.exe"] = new RecentApp(@"C:\Fake\ClosedGame.exe", "Closed Game", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        Render();
        if (inputs.Count != 1 || !historyBtn.Content.ToString()!.Contains("(1)")) throw new Exception("History badge");
        plan.ShowHistory = true; Render();
        if (inputs.Count != 2 || inputs[0].id != "vpn" || inputs[1].id != "") throw new Exception("History render & bottom direct order");
        var histMenu = inputs[1].box.ContextMenu;
        if (histMenu.Items.Count != 4) throw new Exception("History remove menu item");
        ((MenuItem)histMenu.Items[3]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        plan.ShowHistory = false; Render();
        if (plan.AppHistory.Count != 0 || inputs.Count != 1) throw new Exception("History removal");
        ContextMenu Menu() => inputs.Single().box.ContextMenu;
        if (Menu().Items.Count != 4) throw new Exception("Actions");
        var menu = Menu();
        menu.Style = (Style)FindResource(typeof(ContextMenu));
        menu.ApplyTemplate();
        if (menu.Template == null) throw new Exception("Menu template");
        void SelectItem(int i) => ((MenuItem)Menu().Items[i]).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        SelectItem(0);
        if (!plan.Routes[file].Locked) throw new Exception("Lock action");
        plan.Offline.Add(file); Render();
        if (((MenuItem)Menu().Items[0]).IsEnabled || (string)((MenuItem)Menu().Items[1]).Header != "Вернуть доступ к сети") throw new Exception("Offline actions");
        SelectItem(2);
        if (hiddenBtn.Visibility!=Visibility.Visible || inputs.Count != 0 || !plan.HiddenApps.Contains(file.ToLowerInvariant()) || !plan.Offline.Contains(file) || !plan.Routes[file].Locked) throw new Exception("Hidden app rules");
        RememberPrompt("test");
        if (!Ask("not shown", "test", "test", "test")) throw new Exception("Muted prompt");
        var panel = new StackPanel();
        var apply = VisibilitySettings(panel);
        var list = (StackPanel)panel.Children.OfType<ScrollViewer>().Single().Content;
        var reveal = ((DockPanel)list.Children[0]).Children.OfType<Button>().Single();
        reveal.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        panel.Children.OfType<CheckBox>().Single().IsChecked = true;
        apply(); Render();
        if (inputs.Count != 1 || plan.HiddenApps.Count != 0 || plan.MutedPrompts.Count != 0) throw new Exception("Restore");
    }
    public static int ShellTest()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var board = new Board(true) { Opacity = 0, ShowInTaskbar = false, ShowActivated = false };
        board.InstallShell();
        int code = 1; string report = "Shell unavailable";
        board.Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() =>
        {
            try
            {
                if (board.tray?.Visible != true) throw new Exception("Tray not ready");
                board.TestActions();
                board.Close();
                if (board.IsVisible || !board.tray.Visible) throw new Exception("Closing must minimize to tray.");
                board.Restore();
                if (!board.IsVisible) throw new Exception("Restore failed");
                var dlg = board.Dialog("Проверка сети", out var inner); dlg.Opacity = 0; dlg.ShowActivated = false;
                if (!dlg.AllowsTransparency || ((SolidColorBrush)((Border)dlg.Content).Background).Color.A == 255) throw new Exception("Glass");
                inner.Children.Add(Note("Пример сообщения"));
                bool sawBlur = false;
                dlg.Loaded += (s, e) =>
                {
                    sawBlur = board.frame.Effect is System.Windows.Media.Effects.BlurEffect && board.dimmer.Visibility == Visibility.Visible;
                    dlg.Dispatcher.BeginInvoke(new Action(dlg.Close));
                };
                dlg.ShowDialog();
                if (!sawBlur || board.frame.Effect != null || board.dimmer.Visibility != Visibility.Collapsed) throw new Exception("Backdrop blur failed");
                board.ExitTray();
                if (board.IsVisible || board.tray.Visible) throw new Exception("Exit failed");
                report = "PASS: iZolate VPN page and Telegram target (simulated click) at 1060x560 and 1330x820, automatic subscription selection and backoff, muted trial bypass, family cards, 905 on-wire centre checks, 180 motion steps without relayout, browser selection, domain addition and removal, locked and offline controls, Graphite, browser chains, lift and wire animation, grid at 1060/1160/1240/1330, rail pages, compact layout, pulses on/off, tray, glass dialog, per-app menu, lock, offline state, hide + restore, mute + reset, VPN-only ping interval, exit"; code = 0;
            }
            catch (Exception e) { report = e.ToString(); }
            finally { File.WriteAllText("shelltest.txt", report); app.Shutdown(code); }
        }));
        return app.Run(board);
    }
}
