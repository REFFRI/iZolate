using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using WirePath=System.Windows.Shapes.Path;

public partial class Board
{
    void AlignHeaders()
    {
        if(netHead==null||appsHead==null||left==null||right==null||providerHost==null)return;
        static double Gutter(ScrollViewer view)=>view.ComputedVerticalScrollBarVisibility==Visibility.Visible && view.ViewportWidth>0
            ?Math.Clamp(view.ActualWidth-view.ViewportWidth,0,45):0;
        var edge=9+Gutter(left);
        netHead.Margin=new Thickness(0,0,edge,0);
        providerHost.Padding=new Thickness(0,12,edge,0);
        appsHead.Margin=new Thickness(9,0,4+Gutter(right),0);
    }
    void Lift(Border box)
    {
        var offset=new TranslateTransform();
        box.RenderTransform=offset;
        void Move(double y)
        {
            if(!plan.Animate || !SystemParameters.ClientAreaAnimation)return;
            offset.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(y,TimeSpan.FromMilliseconds(145)){
                EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut}});
        }
        box.MouseEnter+=(_,_)=>Move(-2.5);
        box.MouseLeave+=(_,_)=>Move(0);
    }
    Point Port(Border box,double x)
    {
        var offset=box.RenderTransform as TranslateTransform;
        return box.TranslatePoint(new Point(x-(offset?.X??0),38-(offset?.Y??0)),wires);
    }
    string? newWirePath;
    string newWireId="";
    double newWireStart;
    Border? lastNudge;
    void QueueConnection(string path,string id)
    {
        if(!plan.Animate || page!=0 || !SystemParameters.ClientAreaAnimation)return;
        newWirePath=path;newWireId=id;newWireStart=ClockSeconds;lastNudge=null;
    }
    static void Nudge(Border card,double direction)
    {
        if(card.RenderTransform is not TranslateTransform offset)return;
        var beat=new DoubleAnimationUsingKeyFrames{FillBehavior=FillBehavior.Stop};
        void Frame(double value,int ms)=>beat.KeyFrames.Add(new EasingDoubleKeyFrame(direction*value,KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(ms)),
            new QuadraticEase{EasingMode=EasingMode.EaseInOut}));
        Frame(0,0);Frame(3,78);Frame(-1.25,162);Frame(0,265);
        offset.BeginAnimation(TranslateTransform.XProperty,beat);
    }
    void RevealConnection(Border src,Border dest,WirePath line,Cable curve,string id)
    {
        if(newWirePath==null || !plan.Animate)return;
        var elapsed=ClockSeconds-newWireStart;
        if(elapsed>=.44){newWirePath=null;lastNudge=null;return;}
        if(newWireId!=id || !targets.TryGetValue(dest,out var target) || !string.Equals(target,newWirePath,StringComparison.OrdinalIgnoreCase))return;
        if(lastNudge!=dest){Nudge(src,1);Nudge(dest,-1);lastNudge=dest;}
        // Reveal by distance without changing layout or rebuilding the geometry.
        var fade=new DoubleAnimation(0,1,TimeSpan.FromSeconds(.44)){
            BeginTime=TimeSpan.FromSeconds(-elapsed),FillBehavior=FillBehavior.Stop,
            EasingFunction=new CubicEase{EasingMode=EasingMode.EaseOut}};
        var head=new GradientStop(Colors.White,-.10);
        var tail=new GradientStop(Colors.Transparent,0);
        var mask=new LinearGradientBrush{StartPoint=new Point(0,.5),EndPoint=new Point(1,.5)};
        mask.GradientStops.Add(head);mask.GradientStops.Add(tail);
        line.OpacityMask=mask;
        DoubleAnimation Sweep(double start)=>new DoubleAnimation(start,start+1.10,TimeSpan.FromSeconds(.40)){
            BeginTime=TimeSpan.FromSeconds(-elapsed),EasingFunction=new CubicEase{EasingMode=EasingMode.EaseInOut}};
        head.BeginAnimation(GradientStop.OffsetProperty,Sweep(-.10));
        var end=Sweep(0);end.Completed+=(_,_)=>line.OpacityMask=null;
        tail.BeginAnimation(GradientStop.OffsetProperty,end);
        line.BeginAnimation(UIElement.OpacityProperty,fade);
        if(pulses.Count>0 && pulses[^1].Curve==curve)
            pulses[^1].Blob.BeginAnimation(UIElement.OpacityProperty,new DoubleAnimation(0,0,TimeSpan.FromSeconds(Math.Max(0,.37-elapsed))){FillBehavior=FillBehavior.Stop});
    }
}
