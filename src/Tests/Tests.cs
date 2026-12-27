using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json.Nodes;
static class Tests
{
    static void CheckFamilies()
    {
        const string main = @"C:\Vendor\Product\Editor.exe", helper = @"C:\Vendor\Product\bin\Network.exe", other = @"C:\Vendor\Product\Other.exe";
        var plan = new Plan { Nets = Profiles.Parse("hy2://secret@example.org:443#VPN", "", false) };
        var vpn = plan.Nets.Single();
        plan.Routes[main] = new(vpn.Id, true);
        var processes = new ProcInfo[]{new(10,0,1,main),new(11,10,2,main),new(12,11,3,helper),
            new(13,11,4,@"C:\Vendor\Product2\Other.exe"),new(14,12,5,other),new(15,10,0,@"C:\Vendor\Product\TooOld.exe")};
        var tree = Families.Resolve(plan, processes);
        if (tree.Count != 2 || tree[helper] != main || tree[other] != main) throw new Exception("Process ancestry");
        plan.Children = tree;
        var orphaned = processes.Where(p => p.Id!=11).ToArray();
        if (Families.Resolve(plan, orphaned).Count!=2) throw new Exception("Exited launcher");
        var recycled = orphaned.Select(p => p.Id==12 ? p with { Started=100 } : p);
        if (Families.Resolve(plan, recycled).ContainsKey(helper)) throw new Exception("Recycled PID");
        if (Families.Resolve(plan, processes.Append(new ProcInfo(19, 0, 9, helper))).ContainsKey(helper)) throw new Exception("Shared helper");
        if (Families.Resolve(plan, Array.Empty<ProcInfo>(), _ => true).Count != 2) throw new Exception("Known helpers");
        plan.Separate.Add(other);
        plan.Children = Families.Resolve(plan, processes);
        if (plan.Children.Count != 1 || plan.Locked.Length != 1) throw new Exception("Direct override");
        using var sw = new Switchboard(plan, Array.Empty<string>(), true);
        var cfg = sw.Build(plan, true, true);
        string file = cfg["route"]!["rule_set"]![0]!["path"]!.ToString();
        if (JsonNode.Parse(File.ReadAllText(file))!["rules"]![0]!["process_path"]!.AsArray().Count!=1) throw new Exception("Helper must not be a global rule");
        if (!File.ReadAllText(sw.PolicyPath).Contains("Network.exe")) throw new Exception("Missing PID policy");
        Engine.Check(cfg.ToJsonString(), true);
        plan.Routes[helper] = new(vpn.Id, false);
        plan.Children = Families.Resolve(plan, processes);
        sw.RefreshFamilies(plan);
        if (JsonNode.Parse(File.ReadAllText(file))!["rules"]![0]!["process_path"]!.AsArray().Count != 1) throw new Exception("Independent rule");
        plan.Routes.Remove(helper); plan.Offline.Add(helper);
        if (Families.Resolve(plan, processes).Count != 0) throw new Exception("Offline override");
        plan.AutoChildren = false;
        if (Families.Resolve(plan, processes).Count != 0) throw new Exception("Auto off");
        const string chatApp = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1218.6710.0_x64__2p2nqsd0c76g0\app\ChatGPT.exe",
            codexHelper = @"C:\Program Files\WindowsApps\OpenAI.Codex_26.1218.6710.0_x64__2p2nqsd0c76g0\app\resources\codex.exe";
        var chatPlan = new Plan { Nets = Profiles.Parse("hy2://secret@example.org:443#VPN", "", false) };
        chatPlan.Routes[chatApp] = new(chatPlan.Nets[0].Id, false);
        var chatProcs = new ProcInfo[] { new(100, 4, 10, chatApp), new(101, 100, 12, chatApp), new(102, 101, 15, codexHelper) };
        if (!Families.Resolve(chatPlan, chatProcs, _ => true).TryGetValue(codexHelper, out var chatOwner) || chatOwner != chatApp) throw new Exception("WindowsApps child resolution");
        chatPlan.Children=Families.Resolve(chatPlan,chatProcs);
        var wins=new[]{new AppRow(chatApp,"A",new IntPtr(1),100),new AppRow(chatApp,"B",new IntPtr(2),100)};
        var background=new ProcInfo(103,0,20,@"C:\Other\Quiet.exe");
        var snapshot=chatProcs.Append(background);
        var rows=Desktop.Rows(wins,snapshot,chatPlan,false);
        if(rows.Count!=4 || rows.Select(r=>r.Pid).Distinct().Count()!=3)throw new Exception("Window / worker grouping");
        if(Desktop.Rows(wins,snapshot,chatPlan,true).Count!=5)throw new Exception("All processes");
        var restart=Desktop.Rows(Array.Empty<AppRow>(),new[]{new ProcInfo(104,0,25,chatApp)},chatPlan,false);
        if(restart.Single().Pid!=104)throw new Exception("Stale process after restart");
        var empty = new Plan { Nets=chatPlan.Nets, AutoChildren=false };
        using(var fresh=new Switchboard(empty,Array.Empty<string>(),true))
        {
            Engine.Check(fresh.Build(empty,true).ToJsonString(),true);
            fresh.Change(chatApp,empty.Nets[0].Id).GetAwaiter().GetResult();
        }
        const string listen=@"C:\Users\Tester\Desktop\Listen.exe", webview=@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe";
        var mixed=new Plan();
        mixed.Routes[listen]=new("one",false);
        mixed.Routes[main]=new("two",false);
        var shared=new ProcInfo[]{new(700,0,10,listen),new(701,700,11,webview),new(702,701,12,webview),new(703,0,10,main),
            new(704,703,11,webview),new(705,0,11,webview),new(706,708,1,webview),new(708,0,22,main)};
        mixed.Children=Families.Resolve(mixed,shared);
        if(mixed.Children.ContainsKey(webview)||mixed.LastOwners.Count!=3 || mixed.LastOwners[shared[2]]!=listen ||
            mixed.LastOwners[shared[4]]!=main) throw new Exception("Per-instance shared WebView2");
        var webRows=Desktop.Rows(Array.Empty<AppRow>(),shared,mixed,false);
        if(webRows.Count(x=>x.Owner==listen)!=2 || webRows.Any(x=>x.Pid==705))throw new Exception("WebView2 UI isolation");
        mixed.Separate.Add(webview); Families.Resolve(mixed,shared);
        if(mixed.LastOwners.Count!=0)throw new Exception("Independent webview");
        mixed.Separate.Clear(); mixed.AutoChildren=false; Families.Resolve(mixed,shared);
        if(mixed.LastOwners.Count!=0)throw new Exception("Disabled inheritance");
        if (!Families.Scan().Any(p => p.Id == Environment.ProcessId)) throw new Exception("Process snapshot");

        // Subscription smart-merge test (preserves wired Network.Id across credential rotation)
        var subPlan = new Plan();
        var subMeta = new SubscriptionItem("sub1", "https://usecommunity.world/sub/use_vpn", "MySub");
        var initialList = Profiles.ReadList("hy2://pass1@fr.example.org:443#France\nvless://f23d4c02-40ad-40d1-a546-e828a69e146a@nl.example.org:443?security=tls#NL", subMeta.Id).items;
        var m1 = Profiles.MergeSubscription(subPlan, subMeta, initialList,true);
        if (m1.added != 2 || subPlan.Nets.Count != 2) throw new Exception("Sub initial import");
        string wiredId = subPlan.Nets[0].Id;
        subPlan.Routes[@"C:\Apps\Discord.exe"] = new(wiredId, true);
        var updatedList = Profiles.ReadList("hy2://rotatedPass@fr.example.org:8443#France\ntrojan://newpass@de.example.org:443#Germany", subMeta.Id).items;
        var m2 = Profiles.MergeSubscription(subPlan, subMeta, updatedList);
        if (m2.added != 0 || m2.updated != 1 || m2.unavailable != 1 || subPlan.Nets.Count != 2 || subPlan.Nets[0].Id != wiredId || !subPlan.Routes[@"C:\Apps\Discord.exe"].Locked)
            throw new Exception("Sub merge must preserve wired ID");

        if(subPlan.Nets.Any(n=>n.Title=="Germany")||!subPlan.Nets.Any(n=>n.Title=="NL"))throw new Exception("Unselected network imported");
        var oldPlan=new Plan{Nets=new(){initialList[0] with {SubId=null}}};
        Profiles.MergeSubscription(oldPlan,subMeta,new(){initialList[0]},true);
        var restored=System.Text.Json.JsonSerializer.Deserialize<Plan>(System.Text.Json.JsonSerializer.Serialize(oldPlan))!;
        if(restored.Subscriptions.Single().Url!=subMeta.Url || restored.Nets.Single().SubId!=subMeta.Id)throw new Exception("Saved URL");
        Profiles.MergeSubscription(restored,restored.Subscriptions.Single(),updatedList);
        if(restored.Nets.Single().Config!=updatedList[0].Config)throw new Exception("Selected profile only");
        if(Updater.IsNewer(Updater.CurrentVersion+".0")||Updater.IsNewer(Updater.CurrentVersion)||!Updater.IsNewer("v2.4.0","2.3.2"))throw new Exception("Background update");
        // Zapret benchmark ranking test
        var ranked = ZapBench.Rank(new[]
        {
            new ZapBenchResult("general (ALT2).bat", true, false, true, 120),
            new ZapBenchResult("general (ALT3).bat", true, true, true, 210),
            new ZapBenchResult("general.bat", true, true, true, 145),
            new ZapBenchResult("general (EXP).bat", false, false, false, 0, "timeout")
        });
        if (ranked[0].Preset != "general.bat" || ranked[1].Preset != "general (ALT3).bat" || ranked[2].Score != 2 || ranked[3].Score != 0)
            throw new Exception("ZapBench ranking");

        // Auto-updater version & SHA-256 verification test
        if (!Updater.IsNewer("2.2.0", "2.1.0") || Updater.IsNewer("2.1.0", "2.1.0") || Updater.IsNewer("1.9.9", "2.1.0"))
            throw new Exception("Updater version comparison");
        string tmpUpd = Path.Combine(Path.GetTempPath(), "izolate-upd-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpUpd);
        try
        {
            string fakeZip = Path.Combine(tmpUpd, "pkg.zip");
            using (var z = System.IO.Compression.ZipFile.Open(fakeZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                var e = z.CreateEntry("iZolate.exe");
                using var s = new StreamWriter(e.Open());
                s.Write("MZ-test");
            }
            string goodSha = Updater.ComputeSha256Hex(fakeZip);
            string stage = Path.Combine(tmpUpd, "stage");
            Updater.ExtractVerifiedZip(fakeZip, goodSha, stage);
            if (!File.Exists(Path.Combine(stage, "iZolate.exe"))) throw new Exception("Updater extract");
            bool rejectedBadSha = false;
            try { Updater.ExtractVerifiedZip(fakeZip, new string('0', 64), stage); }
            catch (InvalidDataException) { rejectedBadSha = true; }
            if (!rejectedBadSha) throw new Exception("Updater must reject bad SHA-256");
        }
        finally { try { Directory.Delete(tmpUpd, true); } catch { } }

        // 1-RTT server ping test on loopback
        int loopRtt = ServerPing.MeasureRttAsync("127.0.0.1", 0, true).GetAwaiter().GetResult();
        if (loopRtt < 0 || loopRtt > 100) throw new Exception("1-RTT ping failed");
    }
    static async System.Threading.Tasks.Task TestSwitch(Plan p)
    {
        var path = p.Locked.Single();
        string other = @"C:\test\Firefox.exe";
        using var live = new Switchboard(p, new[] { other });
        var cfg = live.Build(p);
        Engine.Check(cfg.ToJsonString(), true);
        p.RejectUnknown=true;
        var guarded=live.Build(p);
        if(guarded["route"]!["rules"]!.AsArray().Last()!["action"]!.ToString()!="reject")throw new Exception("strict rule");
        Engine.Check(guarded.ToJsonString(),true);
        p.RejectUnknown=false;
        // Only a loopback control socket. No TUN, routes, DNS, guards or traffic inbounds.
        cfg.Remove("inbounds"); cfg.Remove("route");
        var si = new System.Diagnostics.ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "sing-box.exe"), "run -c stdin") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardError = true, StandardInputEncoding = new UTF8Encoding(false) };
        using var proc = System.Diagnostics.Process.Start(si)!;
        try
        {
            proc.StandardInput.Write(cfg.ToJsonString()); proc.StandardInput.Close(); await System.Threading.Tasks.Task.Delay(700);
            for (int i = 0; i < 50; i++)
            {
                if (proc.HasExited) throw new Exception(proc.StandardError.ReadToEnd());
                try { if (await live.Current(path) == p.Routes[path].Id) break; } catch (System.Net.Http.HttpRequestException) { }
                await System.Threading.Tasks.Task.Delay(100);
            }
            if(!(await live.Connections()).Contains("downloadTotal"))throw new Exception("connections");
            await live.Change(path, p.Nets.Last().Id);
            if (await live.Current(other) != "direct") throw new Exception("other rule changed");
            try { await live.Change(path, ""); throw new Exception("locked fallback"); } catch (System.Net.Http.HttpRequestException) { }
            await live.Change(other, p.Nets[0].Id); await live.Change(other, "");
            await live.Change(path, p.Routes[path].Id);
        }
        finally { if (!proc.HasExited) proc.Kill(); proc.WaitForExit(); }
    }
    public static int Run()
    {
        try
        {
            var app = new System.Windows.Application(); var board = new Board(true); board.Snapshot(); new Board(true).Snapshot(true);
            Board.TestLiveTools(); CheckFamilies();
            var batch = string.Join("\n", Enumerable.Range(1, 100).Select(i => "hy2://pass@server" + i + ".example.org:443#N" + i));
            var parsed = Profiles.ReadList(Convert.ToBase64String(Encoding.UTF8.GetBytes(batch + "\nbad://unsupported")));
            if (parsed.items.Count != 100 || parsed.rejected != 1) throw new Exception("batch");
            var example = @"C:\Test\chrome.exe";
            var check = new Plan(); var node = ZapProfile.Read("general.bat"); check.Nets.Add(node); check.Routes[example] = new(node.Id, false);
            if(!SiteRule.Parse("https://Example.org/path?q=1, *.example.org").SequenceEqual(new[]{"example.org"}))throw new Exception("URL normalization");
            var domains = SiteRule.Parse(".ru пример.рф *.Ru");
            if (domains.Length != 2 || domains[0] != "ru") throw new Exception("domain parser");
            using (var sw = new Switchboard(check, Array.Empty<string>(), true))
            {
                foreach (var mode in new[] { 1, 2 })
                {
                    check.Sites[example] = new SiteRule(mode, domains, true);
                    var cfg = sw.Build(check);
                    if (cfg["route"]!["rules"]!.AsArray().Count != 4) throw new Exception("site routing");
                    Engine.Check(cfg.ToJsonString(), true);
                }
                check.Routes[example] = new(node.Id, true);
                if (sw.Build(check)["route"]!["rules"]!.AsArray().Count != 2) throw new Exception("lock override");
            }
            Preflight.Test(); Recovery.VerifyAll(); ZapProfile.CheckFiles(); System.Threading.Tasks.Task.Run(RelayTests.Run).GetAwaiter().GetResult();
            foreach (var name in ZapProfile.Names)
            {
                var n = ZapProfile.Read(name);
                var parts = n.Program!.Arguments("false");
                if (!parts.Contains("--name=GooglevideoWS") || !parts.Contains("--wf-tcp-empty=1") || parts[0] != "--wf-raw-filter=false" || parts.Any(x => x.Contains("%"))) throw new Exception("filter");
            }
            var data = "hy2://secret@example.org:443?sni=example.org&obfs=salamander&obfs-password=test#Hy2\nhysteria://example.org:443?auth=pass&upmbps=8&downmbps=30\nvless://f23d4c02-40ad-40d1-a546-e828a69e146a@example.org:443?security=tls&type=ws\ntrojan://test@example.org:443";
            var p = new Plan { Nets = Profiles.Parse(Convert.ToBase64String(Encoding.UTF8.GetBytes(data)), "", false) };
            p.Nets.AddRange(Profiles.Parse("127.0.0.1:1080", "Zapret", true));
            if (p.Nets.Count != 5) throw new Exception("import");
            foreach (var n in p.Nets) p.Routes[@"C:\Приложения\" + n.Id + ".exe"] = new(n.Id, n.Title == "Hy2");
            string json = p.Make();
            if (p.Locked.Length != 1 || JsonNode.Parse(json)!["route"]!["final"]!.ToString() != "direct") throw new Exception("rules");
            Engine.Check(json, true); System.Threading.Tasks.Task.Run(() => TestSwitch(p)).GetAwaiter().GetResult();
            foreach (string bad in new[] { "1.2.3.4:1080", "https://example.org", "socks5://example.org:443" }) { try { Profiles.Parse(bad, "", true); throw new Exception("bad zapret accepted"); } catch (FormatException) { } }
            var bytes = Encoding.UTF8.GetBytes(data);
            if (!Vault.Transform(Vault.Transform(bytes, true), false).SequenceEqual(bytes)) throw new Exception("DPAPI");
            File.WriteAllText("selftest.txt", "PASS · selected subscription refresh, re-link and stored URL, normalized version, auto choice, failover, traffic aggregation, local connections API, unmatched reject, process families, orphan and PID reuse, automatic windows and background rows, start with no assignments, PID-based shared WebView2, real child routing and independent override, live process diagnostics, IPv6 policy, new EXE hot routing with persistent TCP stream, preflight conflicts, Flowseal 2 profiles, TCP/UDP + hostname echo via gate + direct, live domain routing, lock override, HTTP .ru include/exclude + suffix boundaries, local HTTP 204 probe + TLS delay path and failure handling, hot swap + disabled gate, themes, groups, batch100, config, routing, HY1, HY2, VLESS, Trojan, SOCKS, validation, DPAPI, live selectors + locked direct rejection"); return 0;
        }
        catch (Exception e) { File.WriteAllText("selftest.txt", e.ToString()); return 1; }
    }
}
