using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using J = System.Text.Json.Nodes.JsonObject;

sealed class Switchboard : IDisposable
{
    readonly FamilyFiles families = new();
    readonly Dictionary<string,string> late=new(StringComparer.OrdinalIgnoreCase);
    public string PolicyPath=>families.PolicyPath;
    public bool DirectIPv4 { get; private set; }
    public void RefreshInstances(Plan plan)=>families.Policy(plan);
    Plan? runningPlan;
    public void RefreshFamilies(Plan plan)
    {
        if(runningPlan!=null)families.Refresh(plan,late);
    }
    public bool IsLate(string path)=>!slots.ContainsKey(path);
    readonly Dictionary<string, string> slots = new(StringComparer.OrdinalIgnoreCase);
    readonly HttpClient client;
    public ZapGate? Gate { get; }
    readonly string endpoint, secret;
    public Switchboard(Plan plan, IEnumerable<string> windows, bool loopbackTest = false)
    {
        if (plan.Nets.Any(n => n.Program != null)) Gate = new ZapGate(loopbackTest);
        foreach (var path in plan.Routes.Keys.Concat(plan.Sites.Keys).Concat(windows).Distinct(StringComparer.OrdinalIgnoreCase))
            slots.Add(path, "app-" + slots.Count);
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try { endpoint = listener.LocalEndpoint.ToString()!; } finally { listener.Stop(); }
        secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        client = new HttpClient(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
        {
            BaseAddress = new Uri("http://" + endpoint + "/proxies/"),
            Timeout = TimeSpan.FromSeconds(7)
        };
        client.DefaultRequestHeaders.Authorization = new("Bearer", secret);
    }

    public J Build(Plan plan, bool trackChildren = false, bool directIPv4 = false)
    {
        var cfg = JsonNode.Parse(plan.Make(Gate))!.AsObject();
        cfg["experimental"] = new J { ["clash_api"] = new J { ["external_controller"] = endpoint, ["secret"] = secret } };
        var rules = new JsonArray(); var outs = new JsonArray(new J { ["type"] = "direct", ["tag"] = "direct" });
        foreach (var n in plan.Nets) { var o = n.Program == null ? JsonNode.Parse(n.Config)!.AsObject() : Gate!.Outbound(); o["tag"] = n.Id; outs.Add(o); }
        var sets = new JsonArray();
        foreach (var (path, tag) in slots)
        {
            var link = plan.Routes.GetValueOrDefault(path, new Link("", false));
            var choices = new JsonArray();
            if (!link.Locked) choices.Add("direct");
            foreach (var n in plan.Nets) choices.Add(n.Id);
            outs.Add(new J { ["type"] = "selector", ["tag"] = tag, ["outbounds"] = choices, ["default"] = link.Id == "" ? "direct" : link.Id, ["interrupt_exist_connections"] = true });
            string? group = null;
            if (trackChildren)
            {
                sets.Add(families.Add(path, tag));
                group = "family-" + tag;
            }
            if(!trackChildren) SiteRule.Add(rules, plan, path, link, group);
            var rule = SiteRule.Scope(path, group);
            rule["action"] = "route"; rule["outbound"] = tag; rules.Add(rule);
        }
        if(trackChildren)
        {
            runningPlan=plan;
            families.AddSites(plan,sets,rules);
            families.AddNetworks(plan,sets,rules);
            DirectIPv4=directIPv4;
            if(directIPv4)
            {
                families.DirectFallback(sets);
                // Reject public IPv6 early only for direct flows with no upstream
                // IPv6 route. VPNs and private/local IPv6 destinations stay usable.
                rules.Insert(0,new J{["type"]="logical",["mode"]="and",["rules"]=new JsonArray(
                    new J { ["ip_cidr"]="2000::/3" },
                    new J { ["rule_set"]="ipv6-vpn",["invert"]=true }),
                    ["action"]="reject"});
            }
            foreach(string path in plan.Separate)
                if(!slots.ContainsKey(path)&&!plan.Routes.ContainsKey(path))late[path]="";
            families.Refresh(plan,late);
        }
        if (sets.Count != 0)
        {
            cfg["route"]!["rule_set"] = sets;
            cfg["route"]!["find_process"] = true;
        }
        if (plan.RejectUnknown) rules.Add(new J { ["action"] = "reject" });
        cfg["route"]!["rules"] = rules; cfg["outbounds"] = outs; return cfg;
    }
    public async Task<string> Connections() => await client.GetStringAsync("/connections");
    public async Task<int> Delay(string id, string target = "https://www.gstatic.com/generate_204")
    {
        var url = Uri.EscapeDataString(target);
        var data = await client.GetStringAsync(Uri.EscapeDataString(id) + "/delay?timeout=5000&url=" + url);
        return JsonNode.Parse(data)?["delay"]?.GetValue<int>() ?? -1;
    }
    public async Task<string> Current(string path)
    {
        var response = await client.GetStringAsync(slots[path]);
        return JsonNode.Parse(response)!["now"]!.GetValue<string>();
    }
    public async Task Change(string path, string id)
    {
        if(!slots.ContainsKey(path))
        {
            var plan=runningPlan??throw new InvalidOperationException("Списки приложений ещё не готовы.");
            if(!Path.IsPathFullyQualified(path)||!path.EndsWith(".exe",StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Для подключения нужен полный путь к EXE.");
            if(id!=""&&!plan.Nets.Any(n=>n.Id==id))throw new InvalidOperationException("Сеть недоступна.");
            if(plan.Routes.TryGetValue(path,out var existing)&&existing.Locked&&id=="")
                throw new InvalidOperationException("Замок запрещает прямое подключение.");
            bool known=late.TryGetValue(path,out var before);
            late[path]=id;
            try{families.Refresh(plan,late,id);}
            catch
            {
                if(known)late[path]=before!;else late.Remove(path);
                families.Refresh(plan,late);
                throw;
            }
            return;
        }
        string target = id == "" ? "direct" : id;
        using var body = new StringContent(new J { ["name"] = target }.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await client.PutAsync(slots[path], body);
        response.EnsureSuccessStatusCode();
        if (await Current(path) != target) throw new IOException("Ядро не подтвердило маршрут.");
    }
    public void Dispose() { families.Dispose(); Gate?.Dispose(); client.Dispose(); }
}
