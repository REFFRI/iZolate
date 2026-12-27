using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Text.Json;
using Microsoft.Win32;

public partial class Board
{
    readonly string[] pages = { "Главная", "Браузеры", "iZolate VPN" };
    readonly List<Button> rail = new();
    int page;
    bool clockReady,rendering;
    TimeSpan lastFrame=TimeSpan.MinValue;
    sealed record Pulse(Cable Curve, double[] Distances, Border Blob, MatrixTransform Transform,double Phase,double Strength);
    readonly List<Pulse> pulses=new();
    readonly List<(Border source,Border destination,System.Windows.Shapes.Path wire,bool chosen)> links=new();

    // The line and the moving light use the same cubic. Lookup is by distance,
    // so the light neither cuts across bends nor accelerates through the middle.
    readonly record struct Cable(Point Start, Point End)
    {
        Point C1 => new(Start.X + 72, Start.Y);
        Point C2 => new(End.X - 72, End.Y);
        public PathGeometry Geometry()
        {
            var figure = new PathFigure { StartPoint=Start };
            figure.Segments.Add(new BezierSegment(C1,C2,End,true));
            var geometry = new PathGeometry(new[] { figure });
            geometry.Freeze();
            return geometry;
        }
        public Point At(double t)
        {
            double u=1-t;
            return Start + (C1-Start)*(3*u*u*t) + (C2-Start)*(3*u*t*t) + (End-Start)*(t*t*t);
        }
        public Vector Tangent(double t)
        {
            double u=1-t;
            return (C1-Start)*(u*u) + (C2-C1)*(2*u*t) + (End-C2)*(t*t);
        }
        public double[] Lengths()
        {
            const int steps=160;
            var lengths=new double[steps+1];
            var prev=Start;
            for(int i=1;i<=steps;i++)
            {
                var point=At(i/(double)steps);
                lengths[i]=lengths[i-1]+(point-prev).Length;
                prev=point;
            }
            return lengths;
        }
        public static double Parameter(double[] lengths,double fraction)
        {
            double distance=lengths[^1]*fraction;
            int hi=Array.BinarySearch(lengths,distance);
            if(hi>=0)return hi/(double)(lengths.Length-1);
            hi=Math.Clamp(~hi,1,lengths.Length-1);
            double f=(distance-lengths[hi-1])/Math.Max(.000001,lengths[hi]-lengths[hi-1]);
            return (hi-1+f)/(lengths.Length-1);
        }
    }
    void Highlight()
    {
        foreach(var l in links)
        {
            bool active=l.source.IsMouseOver||l.destination.IsMouseOver;
            l.wire.StrokeThickness=active?4:l.chosen?3:1.5;
            l.wire.Opacity=active?1:l.chosen?.83:.32;
        }
    }
    void AddPulse(Cable curve,SolidColorBrush brush,bool assigned)
    {
        var glow = new RadialGradientBrush();
        var c = brush.Color;
        glow.GradientStops.Add(new GradientStop(Colors.White, 0));
        glow.GradientStops.Add(new GradientStop(Color.FromRgb((byte)((c.R+255)/2),(byte)((c.G+255)/2),(byte)((c.B+255)/2)), .26));
        glow.GradientStops.Add(new GradientStop(c,.56));
        glow.GradientStops.Add(new GradientStop(Color.FromArgb(0,c.R,c.G,c.B),1));
        glow.Freeze();
        var bubble = new Border { Width=assigned?29:19, Height=assigned?10:7, Background=glow,
            RenderTransform=new MatrixTransform(), UseLayoutRounding=false, SnapsToDevicePixels=false, IsHitTestVisible=false };
        wires.Children.Add(bubble);
        pulses.Add(new Pulse(curve,curve.Lengths(),bubble,(MatrixTransform)bubble.RenderTransform,
            (curve.End.Y*.0047+.16)%1,assigned?1:.48));
    }
    static double ClockSeconds=>System.Diagnostics.Stopwatch.GetTimestamp()/(double)System.Diagnostics.Stopwatch.Frequency;
    void OnFrame(object? sender,EventArgs args)
    {
        var stamp=((RenderingEventArgs)args).RenderingTime;
        if(stamp==lastFrame)return;
        lastFrame=stamp;
        Flow();
    }
    void Flow()=>Flow(sampleData?0:ClockSeconds);
    void Flow(double seconds)
    {
        if(page==1)
        {
            foreach(var p in sampleData?rulePulses:visiblePulses)
            {
                if(p.track.ActualWidth<=30){p.bubble.Opacity=0;continue;}
                var t=((seconds/2.65+p.phase)%1)*1.24;
                p.bubble.Opacity=Math.Clamp(Math.Min(t,1-t)*8,0,1);
                ((TranslateTransform)p.bubble.RenderTransform).X=(t-.5)*(p.track.ActualWidth-22);
            }
            return;
        }
        foreach(var p in pulses)
        {
            double t=((seconds/2.65+p.Phase)%1)*1.24;
            p.Blob.Opacity=Math.Clamp(Math.Min(t,1-t)*8,0,1)*p.Strength;
            if(t>=1)continue;
            double u=Cable.Parameter(p.Distances,t);
            Point center=p.Curve.At(u);
            Vector tangent=p.Curve.Tangent(u);
            if(tangent.LengthSquared<.000001)continue;
            tangent.Normalize();
            // Transform the local centre to the curve after rotation. Keeping the
            // offset in the matrix also avoids layout rounding at fractional DPI.
            double x=p.Blob.Width*.5, y=p.Blob.Height*.5;
            p.Transform.Matrix=new Matrix(tangent.X,tangent.Y,-tangent.Y,tangent.X,
                center.X-x*tangent.X+y*tangent.Y,center.Y-x*tangent.Y-y*tangent.X);
        }
    }
    void SyncClock()
    {
        bool run=!sampleData && !exiting && IsVisible && WindowState!=WindowState.Minimized && plan.Animate && (page==0?pulses.Count>0:rulePulses.Count>0) && openDialogs==0;
        if(run==rendering)return;
        rendering=run;
        if(run)CompositionTarget.Rendering+=OnFrame;
        else CompositionTarget.Rendering-=OnFrame;
    }
    void SetupRail()
    {
        navigation.Children.Clear(); tools.Children.Clear(); rail.Clear();
        void Item(string symbol,string text,Action click,bool lower=false)
        {
            var b=Btn("",click); System.Windows.Automation.AutomationProperties.SetName(b,text); b.ToolTip=text; b.BorderThickness=new Thickness(0); b.Padding=new Thickness(0);
            b.Margin=new Thickness(0,0,0,5); b.Height=42;
            var panel=new StackPanel { Orientation=Orientation.Horizontal, Width=144 };
            var glyph=T(symbol,17); glyph.FontFamily=new FontFamily("Segoe MDL2 Assets"); glyph.Width=39; glyph.TextAlignment=TextAlignment.Center;
            panel.Children.Add(glyph); panel.Children.Add(T(text,14,bold:true)); b.Content=panel;
            rail.Add(b); (lower?tools:navigation).Children.Add(b);
        }
        var icons=new[]{"\uE80F","\uE774","\uEA18"};
        for(int i=0;i<pages.Length;i++){int index=i;Item(icons[i],pages[i],()=>Navigate(index));}
        Item("\uE9CE","Диагностика",()=>NetworkCheck(this,new()),true);
        Item("\uE713","Настройки",()=>Settings(this,new()),true);
        RailLayout();
        if(clockReady)return;
        clockReady=true;
        pageScroll.ScrollChanged+=(_,_)=>UpdateVisiblePulses();
        IsVisibleChanged+=(_,_)=>SyncClock(); StateChanged+=(_,_)=>SyncClock();
        Closed+=(_,_)=>{CompositionTarget.Rendering-=OnFrame;rendering=false;};
    }
    void MeterLayout()
    {
        meter.Visibility=Engine.Running||demoTraffic?Visibility.Visible:Visibility.Collapsed;
        bool small=brand.Visibility!=Visibility.Visible;
        meter.Padding=new Thickness(small?1:12,10,small?1:12,10);
        meter.BorderThickness=new Thickness(small?0:1);
        speedLabel.Text=small?"TUN":"Скорость TUN";
        downRate.FontSize=upRate.FontSize=small?11:14;
        downRate.TextWrapping=upRate.TextWrapping=small?TextWrapping.Wrap:TextWrapping.NoWrap;
    }
    bool demoTraffic;
    void RailLayout()
    {
        bool compact=ActualWidth>0 && ActualWidth<1240;
        railWidth.Width=new GridLength(compact?68:184);
        brand.Visibility=compact?Visibility.Collapsed:Visibility.Visible;
        MeterLayout();
        for(int i=0;i<rail.Count;i++)
        {
            var b=rail[i]; var panel=(StackPanel)b.Content;
            panel.Width=compact?39:144;
            panel.Children[1].Visibility=brand.Visibility;
            b.Background=i==page?new SolidColorBrush(dark?Color.FromRgb(32,38,64):Color.FromRgb(230,235,255)):Brushes.Transparent;
            foreach(TextBlock text in panel.Children) text.Foreground=B(i==page?"#4055ED":"#19253A");
        }
    }
    void Navigate(int index)
    {
        selected=null; page=index; pageTitle.Text=page==1?"Правила для браузера":pages[page];
        surface.Visibility=columns.Visibility=page==0?Visibility.Visible:Visibility.Collapsed;
        pageScroll.Visibility=page==1?Visibility.Visible:Visibility.Collapsed;
        vpnOffer.Visibility=page==2?Visibility.Visible:Visibility.Collapsed;
        pageFooter.Visibility=page==2?Visibility.Collapsed:Visibility.Visible;
        pageScroll.ScrollToTop(); RailLayout(); SyncClock(); Render();
    }
    string NetworkName(string id)=>id=="" || id=="direct" ? "Провайдер" : plan.Nets.Find(n=>n.Id==id)?.Title ?? "Неизвестная сеть";
    void Rebind(string path)
    {
        if(!Edit() || plan.Offline.Contains(path))return;
        var d=new OpenFileDialog{Filter="Приложения|*.exe",FileName=Path.GetFileName(path)};
        if(d.ShowDialog(this)!=true)return;
        var next=d.FileName;
        if(!string.Equals(Path.GetFileName(next),Path.GetFileName(path),StringComparison.OrdinalIgnoreCase) || plan.Routes.ContainsKey(next)||plan.Sites.ContainsKey(next)||plan.Offline.Contains(next)||plan.Separate.Contains(next)||plan.Children.ContainsKey(next))
        { Notice("Выбери одноимённый EXE без другого правила."); return; }
        if(!Ask($"Перенести правило?\n\n{path}\n→ {next}\n\nПроверь издателя и расположение файла. Замки обновятся при следующем запуске TUN."))return;
        if(plan.Routes.Remove(path,out var link))plan.Routes[next]=link;
        if(plan.Sites.Remove(path,out var sites))plan.Sites[next]=sites;
        if(plan.Automatic.Remove(path))plan.Automatic.Add(next);
        if(plan.Separate.Remove(path))plan.Separate.Add(next);
        if(plan.HiddenApps.Remove(path))plan.HiddenApps.Add(next);
        foreach(var k in plan.Children.Where(x=>x.Value.Equals(path,StringComparison.OrdinalIgnoreCase)).Select(x=>x.Key).ToList())plan.Children.Remove(k);
        plan.AppHistory.Remove(path); Save();
    }
}
