using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;

public partial class Board
{
    readonly Dictionary<string,DateTime> attempted=new();
    bool refreshingSaved;
    List<SubscriptionItem> FailedSubscriptions(Plan target, HashSet<string> failed,DateTime now)
    {
        var ids=target.Nets.Where(n=>IsVpn(n)&&n.SubId!=null&&failed.Contains(n.Id)).Select(n=>n.SubId).ToHashSet();
        return target.Subscriptions.Where(s=>ids.Contains(s.Id) &&
            Uri.TryCreate(s.Url,UriKind.Absolute,out var address) && address.Scheme==Uri.UriSchemeHttps &&
            (!attempted.TryGetValue(s.Id,out var last)||now-last>=TimeSpan.FromMinutes(1)))
            .DistinctBy(s=>s.Id).ToList();
    }

    async Task AutoRefresh(List<SubscriptionItem> requested)
    {
        if(refreshingSaved || busy || sampleData || exiting)return;
        refreshingSaved=true;
        var original=plan.Nets.ToList();
        var originalSubs=plan.Subscriptions.ToList();
        var staged=new Plan{Nets=original.ToList(),Subscriptions=originalSubs.ToList()};
        int ok=0,changed=0;
        try
        {
            tip.Text="VPN не отвечает. Проверяю сохранённые подписки…";
            foreach(var sub in requested)
            {
                if(exiting)return;
                attempted[sub.Id]=DateTime.UtcNow;
                try
                {
                    var (raw,title)=await Profiles.Subscription(sub.Url);
                    var result=await Task.Run(()=>Profiles.MergeSubscription(staged,
                        sub with{Title=string.IsNullOrWhiteSpace(title)?sub.Title:title},Profiles.ReadList(raw,sub.Id).items));
                    changed+=result.updated;ok++;
                }
                catch { /* Leave existing servers intact. Never show URLs from exceptions. */ }
            }
            if(exiting || !plan.Nets.SequenceEqual(original) || !plan.Subscriptions.SequenceEqual(originalSubs))return;
            if(ok==0){tip.Text="Подписка недоступна. Сохранены прежние серверы.";return;}
            if(busy || openDialogs!=0 || dragId!=null)
            {
                foreach(var sub in requested)attempted.Remove(sub.Id);
                checkSubscriptions=true;nextCheck=DateTime.UtcNow.AddSeconds(6);return;
            }
            CommitServers(staged);
            if(changed>0)Render();
            tip.Text=$"Проверено подписок  {ok}/{requested.Count} · Изменено серверов  {changed}"+
                (changed>0&&Engine.Started?" · Новые параметры применятся при следующем запуске TUN.":"");
        }
        catch{tip.Text="Обновление не сохранено. Прежние настройки оставлены.";}
        finally{refreshingSaved=false;}
    }
    void TestSubscriptionTrigger()
    {
        var test=new Plan();
        test.Subscriptions.Add(new("one","https://example.org/a","A"));
        test.Subscriptions.Add(new("two","https://example.org/b","B"));
        test.Subscriptions.Add(new("empty","","C"));
        foreach(var key in new[]{"one","one","two","empty",null})
            test.Nets.Add(new Network("n"+test.Nets.Count,"sample","Hysteria 2","{}",SubId:key));
        var now=DateTime.UtcNow;
        var failed=new HashSet<string>{"n0","n1","n3","n4"};
        if(FailedSubscriptions(test,new(),now).Count!=0 || FailedSubscriptions(test,failed,now).Single().Id!="one")throw new InvalidOperationException("Subscription selection");
        attempted["one"]=now;
        if(FailedSubscriptions(test,failed,now).Count!=0 || FailedSubscriptions(test,failed,now.AddMinutes(2)).Count!=1)throw new InvalidOperationException("Retry interval");
        attempted.Clear();
    }
}
