using System.Windows;
using System.Windows.Media;
using System.Windows.Controls;

public partial class Board
{
    void SetMark()
    {
        var g=new DrawingGroup();
        using(var dc=g.Open())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(32,34,43)),null,new Rect(0,0,100,100),26,26);
            var pen=new Pen(Brushes.White,8){LineJoin=PenLineJoin.Round};
            dc.DrawGeometry(null,pen,Geometry.Parse("M22,23 H70 Q87,23 73,36 L27,64 Q13,77 30,77 H78"));
            dc.DrawEllipse(Brushes.White,null,new Point(22,23),9,9);
            dc.DrawEllipse(Brushes.White,null,new Point(78,77),9,9);
        }
        var source=new DrawingImage(g);source.Freeze();Icon=source;
        markHost.Child=new Image { Source=source, Width=36, Height=36 };
        vpnMark.Source=source;
    }
}
