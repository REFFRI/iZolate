using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Collections.Generic;
using Path=System.IO.Path;

public partial class Board
{
    static readonly Network Provider = new("", "Провайдер","Напрямую","");
    static Brush Wash(string color,double opacity)=>new SolidColorBrush(B(color).Color){Opacity=opacity};
    static TextBlock Glyph(string symbol,string color,double size)
    {
        var g=T(symbol,size,color);
        g.FontFamily=new FontFamily("Segoe MDL2 Assets");g.HorizontalAlignment=HorizontalAlignment.Center;return g;
    }
    FrameworkElement RuleBadge(Network n)
    {
        var icon=Badge(n,ColorOf(n.Id),false);icon.Margin=new Thickness(0); icon.IsHitTestVisible=false;
        ((Border)icon).Background=Brushes.Transparent;
        return icon;
    }
    static FrameworkElement DocumentGlyph()
    {
        var g=new Grid{Width=35,Height=36};g.Children.Add(Glyph("\uE8A5","#8951CE",31));
        var b=new Border{Background=B("#8951CE"),CornerRadius=new CornerRadius(7),Width=15,Height=15,HorizontalAlignment=HorizontalAlignment.Right,VerticalAlignment=VerticalAlignment.Bottom};
        b.Child=new TextBlock{Text="+",FontSize=12,Foreground=dark?Brushes.Black:Brushes.White,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center};
        g.Children.Add(b);return g;
    }
    Button Node(FrameworkElement icon,string name,string detail,string color,string hintText,Action<Button> action)
    {
        var b=Btn("",()=>{});b.Margin=new Thickness(0);b.Padding=new Thickness(0);b.Background=Brushes.Transparent;
        b.BorderBrush=Brushes.Transparent;b.ToolTip=hintText;b.IsEnabled=!busy;
        System.Windows.Automation.AutomationProperties.SetName(b,name+" · "+hintText);
        var col=new StackPanel{Width=134,Margin=new Thickness(0,3,0,3)};
        var plate=new Border{Width=40,Height=40,CornerRadius=new CornerRadius(11),Background=Wash(color,.11),BorderBrush=Wash(color,.32),BorderThickness=new Thickness(1),Child=new Viewbox{Width=32,Height=32,Child=icon}};
        col.Children.Add(plate);
        var title=T(name,13,"#19253A",true);title.TextAlignment=TextAlignment.Center;title.Margin=new Thickness(0,3,0,0);col.Children.Add(title);
        var sub=T(detail,11.5,color);sub.TextAlignment=TextAlignment.Center;col.Children.Add(sub);
        b.Content=col;b.Click+=(_,_)=>action(b);
        b.MouseEnter+=(_,_)=>plate.Background=Wash(color,.24); b.MouseLeave+=(_,_)=>plate.Background=Wash(color,.11);
        return b;
    }
    readonly List<(Border bubble, Grid track, double phase)> rulePulses=new();
    readonly List<(Border bubble, Grid track, double phase)> visiblePulses=new();
    void UpdateVisiblePulses()
    {
        visiblePulses.Clear();
        if(page!=1||!plan.Animate)return;
        foreach(var p in rulePulses)
        {
            double y=p.track.TranslatePoint(new Point(),pageScroll).Y;
            if(y>=-12 && y<=pageScroll.ActualHeight)visiblePulses.Add(p);
        }
    }
    void Connect(Grid grid,int from,int span,string color,bool cut)
    {
        var track=new Grid{VerticalAlignment=VerticalAlignment.Top,Height=12,Margin=new Thickness(0,18,0,0),HorizontalAlignment=HorizontalAlignment.Center,IsHitTestVisible=false};
        track.Width=0;grid.SizeChanged+=(_,_)=>track.Width=Math.Max(0,grid.ActualWidth/grid.ColumnDefinitions.Count-39);
        Grid.SetColumn(track,from); Grid.SetColumnSpan(track,span);
        var wire=new Line{X1=0,X2=1,Y1=0,Y2=0,Stretch=Stretch.Fill,Height=2,StrokeThickness=2,Stroke=Wash(color,cut?.4:.72),VerticalAlignment=VerticalAlignment.Center};
        if(cut)wire.StrokeDashArray=new DoubleCollection{3,3};
        track.Children.Add(wire);
        foreach(var side in new[]{HorizontalAlignment.Left,HorizontalAlignment.Right})
            track.Children.Add(new Ellipse{Width=7,Height=7,Fill=B(color),HorizontalAlignment=side});
        if(!cut && plan.Animate)
        {
            var bubble=new Border{Width=21,Height=7,CornerRadius=new CornerRadius(4),RenderTransform=new TranslateTransform(),Background=new RadialGradientBrush(Colors.White,B(color).Color)};
            track.Children.Add(bubble);rulePulses.Add((bubble,track,(.23+rulePulses.Count*.173)%1));
        }
        grid.Children.Add(track);
    }
    void ShowActions(Button anchor,Action<Action<string,FrameworkElement,Action,bool>> build)
    {
        var list=new StackPanel();
        var pop=new Popup{PlacementTarget=anchor,Placement=PlacementMode.Bottom,AllowsTransparency=true,StaysOpen=false};
        pop.Child=new Border{Background=B("#FFFFFF"),BorderBrush=B("#DFE5EF"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(13),Padding=new Thickness(6),
            Child=new ScrollViewer{MaxHeight=365,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=list}};
        build((title,icon,click,enable)=>{
            var btn=Btn("",()=>{pop.IsOpen=false;if(!busy)click();});
            btn.IsEnabled=enable&&!busy;btn.BorderThickness=new Thickness(0);btn.Margin=new Thickness(0,1,0,1);btn.Padding=new Thickness(9,5,9,5);
            var row=new DockPanel{Width=260};
            Put(row,new Viewbox{Width=30,Height=30,Child=icon,Margin=new Thickness(0,0,10,0)});Put(row,T(title,13));btn.Content=row;list.Children.Add(btn);
        });
        pop.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape)pop.IsOpen=false;};
        pop.IsOpen=true;
    }
    void ChooseRoute(Button anchor,string path,Link link)
    {
        ShowActions(anchor,add=>{
            foreach(var n in plan.Nets.Append(Provider))
                add((link.Id==n.Id?"✓  ":"")+n.Title,RuleBadge(n),()=>Assign(path,n.Id),RouteEdit() && (n.Id!=""||!link.Locked));
            add("Добавить сеть",Glyph("\uE710","#4055ED",18),()=>Add(this,new()),Edit());
        });
    }

    static string BrowserName(string path) => Path.GetFileNameWithoutExtension(path).ToLowerInvariant() switch
    {
        "chrome"=>"Chrome", "msedge"=>"Microsoft Edge", "firefox"=>"Firefox", "opera"=>"Opera",
        "browser"=>"Яндекс Браузер", "brave"=>"Brave", _=>Path.GetFileNameWithoutExtension(path)
    };
    sealed record Choice(string File,string Label);
    readonly Dictionary<string,string> drafts=new(StringComparer.OrdinalIgnoreCase);
    string[] listedBrowsers=Array.Empty<string>();
    string[] BrowserPaths()=>windows.Concat(rows).Select(r=>r.Path).Concat(processes.Select(p=>p.File))
        .Concat(plan.Routes.Keys).Concat(manual).Where(SiteRule.Browser).Concat(plan.Sites.Keys)
        .Concat(browserPath!=null?new[]{browserPath}:Array.Empty<string>())
        .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(BrowserName,StringComparer.OrdinalIgnoreCase)
        .ThenBy(p=>p,StringComparer.OrdinalIgnoreCase).ToArray();

    void BrowserFile(object sender,RoutedEventArgs args)
    {
        if(busy)return;
        var d=new Microsoft.Win32.OpenFileDialog{Filter="Приложения|*.exe"};
        if(d.ShowDialog(this)==true)PickBrowser(d.FileName,true);
    }
    void BrowserProcess(object sender,RoutedEventArgs args)
    {
        if(busy)return;
        var w=Dialog("Выбрать процесс",out var body);
        var filter=new TextBox{Padding=new Thickness(10,8,10,8),ToolTip="Имя, PID или путь"};
        body.Children.Add(T("Поиск по имени, PID или пути",13,"#66748A"));
        filter.Margin=new Thickness(0,7,0,10);body.Children.Add(filter);
        var list=new StackPanel();
        body.Children.Add(new ScrollViewer{MaxHeight=350,Content=list,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        var choices=processes.Where(p=>p.Id!=Environment.ProcessId && p.File.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
            .GroupBy(p=>p.File,StringComparer.OrdinalIgnoreCase).OrderByDescending(g=>SiteRule.Browser(g.Key)).ThenBy(g=>Path.GetFileName(g.Key))
            .Select(g=>new Choice(g.Key,string.Join(", ",g.Select(x=>x.Id)))).ToList();
        void Fill()
        {
            list.Children.Clear();
            foreach(var p in choices.Where(p=>(p.File+" "+p.Label).Contains(filter.Text.Trim(),StringComparison.OrdinalIgnoreCase)))
            {
                var b=Btn("",()=>{w.Close();PickBrowser(p.File,true);});
                b.ToolTip=p.File;b.HorizontalAlignment=HorizontalAlignment.Stretch;b.Padding=new Thickness(8,6,8,6);b.Margin=new Thickness(0,0,4,5);
                var row=new DockPanel{Width=345};
                Put(row,MakeIcon(new AppRow(p.File,"",default,0)));
                Put(row,Caption(Path.GetFileName(p.File),"PID "+p.Label));
                b.Content=row;list.Children.Add(b);
            }
            if(list.Children.Count==0)list.Children.Add(Note("Процесс не найден. Можно выбрать файл через «＋ EXE»."));
        }
        filter.TextChanged+=(_,_)=>Fill();Fill();w.Loaded+=(_,_)=>filter.Focus();w.ShowDialog();
    }
    void PickBrowser(string path,bool remember=false)
    {
        if(busy)return;
        if(!plan.Sites.ContainsKey(path) && (remember || !SiteRule.Browser(path)))
        {
            bool tcp=plan.Nets.Any(n=>n.Id==plan.Routes.GetValueOrDefault(path)?.Id && n.Program!=null);
            if(!StoreSite(path,new SiteRule(1,Array.Empty<string>(),tcp)))return;
        }
        browserPath=path;pageScroll.ScrollToTop();RefreshPage();
    }
    bool StoreSite(string path,SiteRule? site)
    {
        if(!RouteEdit())return false;
        var previous=plan.Sites.GetValueOrDefault(path);
        try
        {
            if(site==null)plan.Sites.Remove(path);else plan.Sites[path]=site;
            Engine.Live?.RefreshFamilies(plan);
            if(!sampleData)plan.Save();
            _=ScanFamilies();
            return true;
        }
        catch(Exception ex)
        {
            if(previous==null)plan.Sites.Remove(path);else plan.Sites[path]=previous;
            try{Engine.Live?.RefreshFamilies(plan);}catch{Notice("Не удалось восстановить правила. Проверь туннель.");}
            Error(ex);return false;
        }
    }
    void RefreshPage()
    {
        visiblePulses.Clear();rulePulses.Clear();pageBody.Children.Clear();ruleSources.Children.Clear();
        ruleBar.Visibility=page==1?Visibility.Visible:Visibility.Collapsed;
        if(page!=1){SyncClock();return;}
        listedBrowsers=BrowserPaths();
        browserPath??=listedBrowsers.FirstOrDefault(p=>plan.Sites.ContainsKey(p))??
            listedBrowsers.FirstOrDefault(p=>plan.Routes.ContainsKey(p))??listedBrowsers.FirstOrDefault();
        foreach(var file in listedBrowsers)
        {
            var active=StringComparer.OrdinalIgnoreCase.Equals(file,browserPath);
            var b=Btn("",()=>PickBrowser(file));b.ToolTip=file;b.Height=39;b.Padding=new Thickness(10,3,13,3);
            b.Margin=new Thickness(0,0,7,6);b.IsEnabled=!busy;
            if(active){b.Background=Wash("#4055ED",.16);b.BorderBrush=B("#4055ED");}
            var content=new StackPanel{Orientation=Orientation.Horizontal};
            var icon=MakeIcon(new AppRow(file,"",default,0));icon.Margin=new Thickness(0);
            content.Children.Add(new Viewbox{Width=22,Height=22,Child=icon,Margin=new Thickness(0,0,8,0)});
            var name=T(BrowserName(file),14,active?"#4055ED":"#19253A",true);name.MaxWidth=160;content.Children.Add(name);
            b.Content=content;ruleSources.Children.Add(b);
        }
        count.Text="";tip.Text="Исключения действуют на домен и его поддомены. Изменения применяются к новым соединениям.";
        if(browserPath==null)
        {
            pageBody.Children.Add(T("Открой браузер или выбери его процесс",20,bold:true));
            pageBody.Children.Add(Note("Можно добавить браузер с диска кнопкой «＋ EXE»."));
            SyncClock();return;
        }
        BrowserPanel(browserPath);
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(UpdateVisiblePulses));
        Flow();SyncClock();
    }
    void BrowserPanel(string path)
    {
        var link=plan.Routes.GetValueOrDefault(path,new Link("",false));
        var n=plan.Nets.FirstOrDefault(x=>x.Id==link.Id)??Provider;
        bool offline=plan.Offline.Contains(path);
        var stored=plan.Sites.GetValueOrDefault(path);
        bool inverse=stored?.Mode==2;
        var rule=stored??new SiteRule(1,Array.Empty<string>(),n.Program!=null);
        if(rule.Mode==0)rule=rule with{Domains=Array.Empty<string>(),Mode=1};
        bool canEdit=RouteEdit()&&!link.Locked&&!offline;
        bool assigned=n.Id!="";
        var main=inverse?Provider:n;
        var other=inverse?n:Provider;
        var accent=assigned?ColorOf(n.Id):"#66748A";
        var route=new Border{Background=B("#FFFFFF"),BorderBrush=B("#DFE5EF"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(14),Padding=new Thickness(12,13,12,10)};
        var grid=new Grid();
        for(int i=0;i<3;i++)grid.ColumnDefinitions.Add(new ColumnDefinition());
        Connect(grid,0,2,accent,offline||!assigned);
        Connect(grid,1,2,"#008979",offline||link.Locked||rule.Domains.Length==0||!assigned);
        void Place(int col,Button b){Grid.SetColumn(b,col);grid.Children.Add(b);}
        var icon=MakeIcon(new AppRow(path,"",default,0));icon.Margin=new Thickness(0);
        var appBtn=Node(icon,BrowserName(path),offline?"Без интернета":"Браузер","#4055ED","Выбрать другой процесс · "+path,_=>BrowserProcess(this,new()));
        Place(0,appBtn);
        var choose=Node(RuleBadge(n),assigned?n.Title:"Выбрать сеть",assigned?(inverse?"Для списка":"По умолчанию"):"Сейчас напрямую",accent,"Выбрать сеть браузера",b=>ChooseRoute(b,path,link));
        choose.IsEnabled=RouteEdit()&&!offline;Place(1,choose);
        var marker=Node(DocumentGlyph(),link.Locked?"Замок": "Провайдер",inverse?"По умолчанию":"Исключения · "+rule.Domains.Length,"#008979","Перейти к доменам",_=>domainBox?.Focus());
        marker.IsEnabled=canEdit;Place(2,marker);
        route.Child=grid;pageBody.Children.Add(route);
        var modeBar=new DockPanel{Margin=new Thickness(0,23,0,12)};
        var flip=Btn(inverse?"Через VPN по умолчанию":"Только эти сайты через VPN",()=>{
            if(rule.Domains.Length>0 && !Ask("Поменять маршруты местами для всех сайтов этого браузера и списка исключений?"))return;
            if(StoreSite(path,rule with{Mode=inverse?1:2})){RefreshPage();}
        });
        flip.IsEnabled=canEdit&&assigned;flip.Padding=new Thickness(12,7,12,7);
        Put(modeBar,flip,Dock.Right);
        Put(modeBar,T(inverse?"Сайты через выбранную сеть":"Сайты через провайдера",19,bold:true));pageBody.Children.Add(modeBar);
        var message=offline?"У приложения отключён интернет. Верни доступ на главной через «⋯».":link.Locked?
            "Замок запрещает прямые исключения. Список сохранён и не применяется.":!assigned?
            "Выбери сеть выше. Пока браузер не подключён, сайты открываются напрямую.":inverse&&rule.Domains.Length==0?
            "Добавь первый домен, чтобы включить обратный режим. Сейчас весь трафик идёт через выбранную сеть.":
            "Все остальные сайты идут через сеть «"+main.Title+"».";
        var desc=Note(message);desc.Margin=new Thickness(0,0,0,13);pageBody.Children.Add(desc);
        var addRow=new DockPanel{Margin=new Thickness(0,0,0,12)};
        var field=new TextBox{Text=drafts.GetValueOrDefault(path,""),Padding=new Thickness(12,9,10,9),IsEnabled=canEdit};
        domainBox=field;
        void Submit()
        {
            if(!canEdit||busy)return;
            try
            {
                var input=SiteRule.Parse(field.Text);
                if(input.Length==0)throw new FormatException("Введи домен или ссылку.");
                var hosts=rule.Domains.Concat(input).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if(hosts.Length>500)throw new FormatException("До 500 доменов на браузер.");
                if(hosts.Length==rule.Domains.Length)throw new FormatException("Этот домен уже в списке.");
                if(StoreSite(path,new SiteRule(inverse?2:1,hosts,rule.Tcp)))
                {
                    drafts.Remove(path);RefreshPage();domainBox?.Focus();
                }
            }catch(FormatException ex){desc.Text=ex.Message;desc.Foreground=B("#BD407B");field.Focus();}
        }
        var add=Btn("＋ Добавить",Submit,true);add.Margin=new Thickness(8,0,0,0);add.IsEnabled=canEdit;
        Put(addRow,add,Dock.Right);
        var wrap=new Grid();wrap.Children.Add(field);
        var placeholder=T("Домен или ссылка, например example.org",14,"#66748A");placeholder.Margin=new Thickness(13,0,0,0);placeholder.IsHitTestVisible=false;
        wrap.Children.Add(placeholder);Put(addRow,wrap);
        void Draft(){drafts[path]=field.Text;placeholder.Visibility=field.Text.Length==0?Visibility.Visible:Visibility.Collapsed;}
        Draft();field.TextChanged+=(_,_)=>Draft();
        DataObject.AddPastingHandler(field,(_,e)=>{
            if(e.DataObject.GetData(DataFormats.UnicodeText) is string text && (text.Contains('\n')||text.Contains('\r')))
            {
                e.CancelCommand();
                field.SelectedText=text.Replace('\r',' ').Replace('\n',' ');
                field.CaretIndex=field.Text.Length;
            }
        });
        field.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Submit();}};
        pageBody.Children.Add(addRow);
        var tcp=new CheckBox{Content="HTTPS через TCP · отключить QUIC на UDP 443",IsChecked=rule.Tcp,Margin=new Thickness(1,2,0,17),IsEnabled=RouteEdit()&&!offline};
        tcp.Click+=(_,_)=>{if(!StoreSite(path,rule with{Tcp=tcp.IsChecked==true}))tcp.IsChecked=rule.Tcp;else RefreshPage();};
        pageBody.Children.Add(tcp);
        count.Text="Доменов  "+rule.Domains.Length;
        if(rule.Domains.Length==0) pageBody.Children.Add(Note("Список пуст. Домены можно вводить по одному или сразу несколько через пробел."));
        foreach(string host in rule.Domains)
        {
            var line=new DockPanel();
            var remove=Btn("×",()=>{
                var updated=rule.Domains.Where(d=>d!=host).ToArray();
                if(StoreSite(path,rule with{Domains=updated,Mode=updated.Length==0?1:rule.Mode})) RefreshPage();
            });
            remove.ToolTip="Удалить "+host;remove.VerticalAlignment=VerticalAlignment.Center;remove.IsEnabled=canEdit;
            remove.FontSize=19;remove.Padding=new Thickness(10,1,10,4);remove.Margin=new Thickness(15,0,0,0);Put(line,remove,Dock.Right);
            var label=offline||link.Locked?"Неактивно":!assigned?"Нет сети браузера":other.Title;
            var shade=offline||link.Locked||!assigned?"#66748A":inverse?accent:"#008979";
            var tag=T(label,13,shade,true);tag.MaxWidth=220;
            Put(line,new Border{Background=Wash(shade,.10),CornerRadius=new CornerRadius(8),Padding=new Thickness(12,5,12,5),VerticalAlignment=VerticalAlignment.Center,Child=tag},Dock.Right);
            var symbol=Glyph("\uE774","#66748A",18);symbol.Margin=new Thickness(0,0,12,0);Put(line,symbol);
            Put(line,T(host,15,bold:true));
            pageBody.Children.Add(new Border{Background=B("#FFFFFF"),BorderBrush=B("#DFE5EF"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(11),Margin=new Thickness(0,0,0,7),Height=53,Padding=new Thickness(15,0,11,0),Child=line});
        }
        if(stored!=null)
        {
            var reset=Btn("Удалить правила браузера",()=>{
                if(Ask("Удалить список доменов и настройки HTTPS? Подключение на главной сохранится.")&&StoreSite(path,null))
                {drafts.Remove(path);browserPath=null;RefreshPage();}
            });
            reset.HorizontalAlignment=HorizontalAlignment.Left;reset.Margin=new Thickness(0,8,0,10);reset.IsEnabled=RouteEdit();pageBody.Children.Add(reset);
        }
    }
    TextBox? domainBox;
    void SnapshotRules(Border root)
    {
        plan.Offline.Add("Spotify.exe");
        plan.Routes["Chrome.exe"]=new("a",false);
        plan.Sites["Chrome.exe"]=new SiteRule(1,new[]{"example.org","maps.example.net","ru"},false);
        Navigate(1);root.UpdateLayout();Flow();status.Text="●  Включено";status.Foreground=B("#008979");start.Content="Выключить";root.UpdateLayout();
        var bitmap=new RenderTargetBitmap(1330,820,96,96,PixelFormats.Pbgra32);
        bitmap.Render(root);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        using var f=File.Create("rules.png");png.Save(f);
    }
}
