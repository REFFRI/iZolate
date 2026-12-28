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

public partial class Board
{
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
    internal static void TestLiveTools()
    {
        if(ReadStats("{\"downloadTotal\":55,\"uploadTotal\":7}")!=new Stats(55,7))throw new Exception("Traffic");
        var ids=new[]{"a","b"}; var check=new Dictionary<string,int>{{"b",50},{"direct",1}};
        if(Best("a",ids,check,1)!=null||Best("a",ids,check,2)!="b")throw new Exception("failover");
        check["a"]=70;if(Best("a",ids,check,0)!=null)throw new Exception("hysteresis");
        check["a"]=130;if(Best("a",ids,check,0)!="b")throw new Exception("auto");
    }
}