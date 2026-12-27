using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

public partial class Board
{
    internal static IEnumerable<(string File, string Parent, int Pid, string Route)> Observed(string data, Plan plan)
    {
        using var doc=JsonDocument.Parse(data);
        if (!doc.RootElement.TryGetProperty("connections",out var list) || list.ValueKind!=JsonValueKind.Array) yield break;
        foreach(var c in list.EnumerateArray())
        {
            var meta=c.GetProperty("metadata");
            var file=meta.GetProperty("processPath").GetString();
            if(string.IsNullOrEmpty(file)) continue;
            var parent=meta.TryGetProperty("routePath",out var p)?p.GetString()??"":"";
            var pid=meta.TryGetProperty("processID",out var id)?id.GetInt32():0;
            var chain=c.GetProperty("chains");
            string? route=null;
            if(chain.ValueKind==JsonValueKind.Array)
                route=chain.EnumerateArray().Select(x=>x.GetString()).FirstOrDefault(name=>name=="direct" || plan.Nets.Any(n=>n.Id==name));
            yield return (file,parent,pid,route??"?");
        }
    }
    void ConnectionDetails(StackPanel panel,Switchboard? live)
    {
        if(live==null || !Engine.Running)return;
        if(live.DirectIPv4)panel.Children.Add(Note("У провайдера не найден шлюз IPv6. Для прямого выхода предпочтителен IPv4."));
        var text=Note("");
        var view=new ScrollViewer{Content=text,MaxHeight=215,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled};
        var button=Btn("Обновить активные соединения",()=>{});
        async void Refresh()
        {
            if(!button.IsEnabled)return;
            button.IsEnabled=false;
            try
            {
                var entries=Observed(await live.Connections(),plan).GroupBy(x=>x)
                    .OrderByDescending(g=>g.Key.Parent!="").ThenBy(g=>Path.GetFileName(g.Key.File))
                    .Select(g=>{
                        var item=g.Key;
                        var name=Path.GetFileName(item.File)+" · PID "+item.Pid;
                        var parent=item.Parent==""?"":Path.GetFileName(item.Parent)+" → ";
                        var net=item.Route=="?"?"Маршрут не определён":NetworkName(item.Route);
                        return parent+name+" → "+net+"   × "+g.Count();
                    }).ToList();
                text.Text=entries.Count==0?"Пока нет активных соединений с известным процессом.":string.Join("\n",entries);
            }
            catch(Exception){text.Text="Не удалось получить активные соединения от ядра.";}
            finally{button.IsEnabled=true;}
        }
        button.Click+=(_,_)=>Refresh();
        panel.Children.Add(button);
        panel.Children.Add(view);
        Refresh();
    }
}
