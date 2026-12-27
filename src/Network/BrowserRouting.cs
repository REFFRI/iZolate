using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using J=System.Text.Json.Nodes.JsonObject;

// Shared live rule sets, scoped inside every rule to one executable.
sealed partial class FamilyFiles
{
    public void AddSites(Plan plan,JsonArray sets,JsonArray rules)
    {
        foreach(string key in new[]{"sites-tcp","sites-sniff","sites-direct"})
            sets.Add(Create(key,key,Array.Empty<string>()));
        UpdateSites(plan);
        rules.Insert(0,new J{["rule_set"]="sites-direct",["action"]="route",["outbound"]="direct"});
        rules.Insert(0,new J{["rule_set"]="sites-sniff",["action"]="sniff",["sniffer"]=new JsonArray("http","tls","quic"),["timeout"]="500ms"});
        rules.Insert(0,new J{["rule_set"]="sites-tcp",["network"]="udp",["port"]=443,["action"]="reject"});
    }
    void UpdateSites(Plan plan)
    {
        if(!entries.ContainsKey("sites-direct"))return;
        var direct=new JsonArray();
        var sniff=new JsonArray();
        var tcp=new JsonArray();
        foreach(var (path,link) in plan.Routes)
        {
            if(plan.Offline.Contains(path))continue;
            var site=plan.Sites.GetValueOrDefault(path);
            bool zap=SiteRule.Browser(path) && plan.Nets.Any(n=>n.Id==link.Id && n.Program!=null);
            if(site?.Tcp??zap)tcp.Add(SiteRule.Scope(path,null));
            if(link.Locked || site==null || site.Mode is not (1 or 2) || site.Domains.Length==0)continue;
            sniff.Add(SiteRule.Scope(path,null));
            var host=new J{["domain_suffix"]=JsonSerializer.SerializeToNode(site.Domains),["invert"]=site.Mode==2};
            direct.Add(new J{["type"]="logical",["mode"]="and",["rules"]=new JsonArray(SiteRule.Scope(path,null),host)});
        }
        void StoreRules(string key,JsonArray items)
        {
            if(items.Count==0){Write(key,Array.Empty<string>());return;}
            var entry=entries[key];
            var json=new J{["version"]=3,["rules"]=items}.ToJsonString();
            if(json==entry.Json)return;
            File.WriteAllText(entry.File+".tmp",json);
            File.Move(entry.File+".tmp",entry.File,true);
            entries[key]=(entry.File,json);
        }
        StoreRules("sites-tcp",tcp);
        StoreRules("sites-sniff",sniff);
        StoreRules("sites-direct",direct);
    }
}
