using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Collections.Generic;
using System.Threading.Tasks;

public partial class Board
{
    readonly Dictionary<string,int> probes=new();
    readonly Dictionary<string,int> failures=new();
    string lastSwitch="";
    void PoolDialog()
    {
        if(!Edit()){ Notice("Останови туннель, чтобы изменить список серверов.");return; }
        var w=Dialog("Автовыбор VPN",out var box);
        box.Children.Add(Note("Отметь минимум два доверенных сервера. Затем включи автовыбор у нужного EXE через меню «⋯» на главной. Каждые 2 минуты сравнивается время запроса через VPN. При смене сервера соединения могут прерваться."));
        var list=new Dictionary<string,CheckBox>();
        foreach(var n in plan.Nets.Where(IsVpn))
        {
            var c=new CheckBox{Content=n.Title+"  ·  "+n.Kind,IsChecked=plan.Pool.Contains(n.Id),Margin=new Thickness(0,5,0,9)};
            list[n.Id]=c;box.Children.Add(c);
        }
        var note=Note("Снятие всех отметок отключает автовыбор. Если никто не ответит, текущий маршрут останется без изменений.");
        box.Children.Add(note);
        box.Children.Add(Btn("Сохранить",()=>{
            var pool=list.Where(x=>x.Value.IsChecked==true).Select(x=>x.Key).ToList();
            if(pool.Count==1){note.Text="Выбери ещё один VPN или сними все отметки.";return;}
            plan.Pool=pool; plan.Automatic.RemoveWhere(p=>!pool.Contains(plan.Routes.GetValueOrDefault(p)?.Id??""));
            Save();w.Close();
        },true));
        w.ShowDialog();
    }
    void ToggleAuto(string path)
    {
        if(!Edit()){Notice("Сначала выключи туннель.");return;}
        if(!plan.Automatic.Remove(path))
        {
            if(plan.Nets.Count(n=>IsVpn(n)&&plan.Pool.Contains(n.Id))<2 || !plan.Pool.Contains(plan.Routes[path].Id))
            { Notice("В разделе «Настройки → Автовыбор VPN» отметь назначенный VPN и хотя бы один резервный сервер.");return; }
            plan.Automatic.Add(path);
        }
        Save();
    }
    internal static string? Best(string current,IEnumerable<string> allowed,Dictionary<string,int> results,int misses)
    {
        var best=allowed.Where(id=>results.ContainsKey(id)).OrderBy(id=>results[id]).FirstOrDefault();
        if(best==null||best==current)return null;
        if(!results.TryGetValue(current,out int ms))return misses>=2?best:null;
        return ms-results[best]>=Math.Max(40,ms*.25)?best:null;
    }
    async Task ApplyPool(Switchboard live)
    {
        if(busy||!Engine.Running||Engine.Live!=live||exiting||openDialogs>0||dragId!=null)return;
        var allowed=plan.Nets.Where(n=>IsVpn(n)&&plan.Pool.Contains(n.Id)).Select(n=>n.Id).ToArray();
        if(allowed.Length<2)return;
        foreach(var id in allowed) failures[id]=probes.ContainsKey(id)?0:failures.GetValueOrDefault(id)+1;
        foreach(var path in plan.Automatic.ToArray())
        {
            if(openDialogs>0||exiting||dragId!=null||Engine.Live!=live||!Engine.Running)return;
            if(plan.Offline.Contains(path)||!plan.Routes.TryGetValue(path,out var link)||!allowed.Contains(link.Id))continue;
            var target=Best(link.Id,allowed,probes,failures[link.Id]);
            if(target==null)continue;
            busy=true;
            try
            {
                await live.Change(path,target);
                plan.Routes[path]=link with { Id=target };
                lastSwitch=$"{DateTime.Now:HH:mm}   {Path.GetFileName(path)}   →   {NetworkName(target)}";
                try{plan.Save();}catch{lastSwitch+="   ·   Сохранить не удалось";}
            }
            catch
            {
                try{await live.Change(path,link.Id);lastSwitch="Переключение отменено. Прежняя сеть восстановлена.";}
                catch{lastSwitch="Не удалось подтвердить сеть. Перезапусти туннель."; }
            }
            finally{busy=false;Render();tip.Text=lastSwitch;}
        }
    }

    sealed record Stats(long Down,long Up);
    static Stats ReadStats(string json)
    {
        using var doc=JsonDocument.Parse(json);
        var root=doc.RootElement;
        return new(root.GetProperty("downloadTotal").GetInt64(),root.GetProperty("uploadTotal").GetInt64());
    }
    static string SizeText(long n)=> n>=1048576?$"{n/1048576d:0.0} МБ":n>=1024?$"{n/1024d:0.0} КБ":$"{n} Б";
    Stats? now;
    Switchboard? monitored;
    bool polling;
    long lastTime;
    async Task MonitorTick()
    {
        if(polling||sampleData||(meter.Visibility!=Visibility.Visible)||!IsVisible||WindowState==WindowState.Minimized)return;
        var live=Engine.Live;
        if(live==null||!Engine.Running){now=null;monitored=null;return;}
        polling=true;
        try
        {
            var json=await live.Connections();
            var data=await Task.Run(()=>ReadStats(json));
            if(live!=Engine.Live)return;
            long time=Environment.TickCount64;
            double seconds=Math.Max(.001,(time-lastTime)/1000d);
            bool first=now==null||monitored!=live||seconds>4;
            downRate.Text=first?"↓  —":"↓  "+SizeText((long)(Math.Max(0,data.Down-now!.Down)/seconds))+"/с";
            upRate.Text=first?"↑  —":"↑  "+SizeText((long)(Math.Max(0,data.Up-now!.Up)/seconds))+"/с";
            now=data;monitored=live;lastTime=time;
        }
        catch{downRate.Text="↓  —"; upRate.Text="↑  —";now=null;}
        finally{polling=false;}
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