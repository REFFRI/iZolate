using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using J = System.Text.Json.Nodes.JsonObject;

static class RelayTests
{
    static (TcpListener tcp, UdpClient udp, int port) Available()
    {
        for (int i = 0; i < 64; i++)
        {
            // Windows can allocate consecutive TCP ports in a reserved UDP range.
            int port = Random.Shared.Next(49152,65536);
            var s = new TcpListener(IPAddress.Loopback, port);
            try
            {
                s.Start();
                return (s, new UdpClient(new IPEndPoint(IPAddress.Loopback, port)), port);
            }
            catch (SocketException ex) when (ex.SocketErrorCode is SocketError.AccessDenied or SocketError.AddressAlreadyInUse) { s.Stop(); }
        }
        throw new IOException("No loopback port available on both protocols");
    }
    public static async Task Run()
    {
        string first = @"C:\Fake\Selected.exe", second = @"C:\Fake\Direct.exe";
        var net = ZapProfile.Read("general.bat"); var plan = new Plan(); plan.Nets.Add(net); plan.Routes[first] = new(net.Id, false);
        using var sw = new Switchboard(plan, new[] { second }, true);
        var cfg = sw.Build(plan, true);
        Engine.Check(cfg.ToJsonString(), true);
        var gate = sw.Gate!; var filter = gate.Reserve();
        var args = net.Program!.Arguments(filter);
        if (!args[0].Contains("tcp.SrcPort>=") || !args[0].Contains("udp.DstPort<=") || !args[0].Contains("ifIdx==") || args.Count(x => x.StartsWith("--wf-raw")) != 1) throw new Exception("scope");
        if (cfg["outbounds"]![1]!["type"]!.ToString() != "socks" || cfg["route"]!["final"]!.ToString() != "direct") throw new Exception("gate bypass");
        var pair = Available(); using var udp = pair.udp; var tcp = pair.tcp; int dest = pair.port;
        var ports = new HashSet<int>();
        while (ports.Count < 6)
        {
            var p = Available(); ports.Add(p.port); p.tcp.Stop(); p.udp.Dispose();
        }
        var ordered = ports.ToArray();
        // Stand in for app paths with local listeners. Keep real sniffing and outbound selection.
        var ins = new JsonArray(); var rules = new JsonArray();
        for (int i = 0; i < 6; i++)
        {
            ins.Add(new J { ["type"] = "direct", ["tag"] = "in" + i, ["listen"] = "127.0.0.1", ["listen_port"] = ordered[i], ["override_address"] = i == 2 ? "localhost" : "127.0.0.1", ["override_port"] = dest });
            if (i == 5)
            {
                // Exercise the same live domain sets before the normal application rule.
                foreach(var item in cfg["route"]!["rules"]!.AsArray().Where(x=>x!["rule_set"]?.ToString().StartsWith("sites-")==true))
                {
                    var rule=item!.DeepClone(); rule["inbound"]="in5"; rules.Add(rule);
                }
                // Use the real Windows process lookup and watch the local rule set change.
                rules.Add(new J { ["inbound"] = "in5", ["rule_set"] = "family-app-0", ["action"] = "route", ["outbound"] = "app-0" });
                foreach(var item in cfg["route"]!["rules"]!.AsArray().Where(x=>x!["rule_set"]?.ToString().StartsWith("late-")==true))
                {
                    var rule=item!.DeepClone(); rule["inbound"]="in5"; rules.Add(rule);
                }
                continue;
            }
            if (i >= 3)
            {
                plan.Sites[first] = new SiteRule(i - 2, new[] { "ru" }, false);
                var start = rules.Count;
                SiteRule.Add(rules, plan, first, plan.Routes[first]);
                foreach (var node in new[] { rules[start]!, rules[start + 1]!["rules"]![0]! })
                {
                    node.AsObject().Remove("process_path"); node["inbound"] = "in" + i;
                }
            }
            rules.Add(new J { ["inbound"] = "in" + i, ["action"] = "route", ["outbound"] = i == 1 ? "app-1" : "app-0" });
        }
        cfg["inbounds"] = ins; cfg["route"]!["rules"] = rules;
        Engine.Check(cfg.ToJsonString(), true);
        var si = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "sing-box.exe"), "run -c stdin") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, StandardInputEncoding = new UTF8Encoding(false), RedirectStandardError = true };
        si.Environment["IZOLATE_PROCESS_POLICY"]=sw.PolicyPath;
        using var child = Process.Start(si)!;
        var error = child.StandardError.ReadToEndAsync();
        try
        {
            gate.Enable(child.Id); child.StandardInput.Write(cfg.ToJsonString()); child.StandardInput.Close();
            await Task.Delay(650); if (child.HasExited) throw new Exception(await error);
            async Task Echo(int i, bool viaGate)
            {
                using var cts = new CancellationTokenSource(3500); var ct = cts.Token;
                byte[] data = { 0x49, 0x5a, 0x32, 0x31 }; var ep = new IPEndPoint(IPAddress.Loopback, ordered[i]);
                using var client = new TcpClient(AddressFamily.InterNetwork); await client.ConnectAsync(ep.Address, ep.Port, ct);
                await client.GetStream().WriteAsync(data, ct);
                using var peer = await tcp.AcceptTcpClientAsync(ct);
                if (gate.Owns(((IPEndPoint)peer.Client.RemoteEndPoint!).Port, false) != viaGate) throw new Exception("TCP wrong path");
                var buf = new byte[4]; if (await peer.GetStream().ReadAsync(buf, ct) != 4 || !buf.SequenceEqual(data)) throw new Exception("TCP content");
                await peer.GetStream().WriteAsync(data, ct);
                if (await client.GetStream().ReadAsync(buf, ct) != 4 || !buf.SequenceEqual(data)) throw new Exception("TCP echo");
                using var uc = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0)); await uc.SendAsync(data, ep, ct);
                var msg = await udp.ReceiveAsync(ct);
                if (!msg.Buffer.SequenceEqual(data) || gate.Owns(msg.RemoteEndPoint.Port, true) != viaGate) throw new Exception("UDP wrong path");
                await udp.SendAsync(msg.Buffer, msg.RemoteEndPoint, ct);
                if (!(await uc.ReceiveAsync(ct)).Buffer.SequenceEqual(data)) throw new Exception("UDP echo");
            }
            await Echo(0, true); await Echo(1, false); await Echo(2, true); if (gate.DomainCount < 1) throw new Exception("No SOCKS domain request");
            async Task HttpProbe(int inbound, string name, bool viaGate)
            {
                using var cts = new CancellationTokenSource(6000); var ct = cts.Token;
                using var client = new TcpClient(AddressFamily.InterNetwork);
                Task<int>? delay = null;
                if (inbound == -2) delay = sw.Delay(net.Id, $"https://localhost:{dest}/generate_204");
                else if (inbound < 0) delay = gate.ProbeYoutube(dest);
                else
                {
                    await client.ConnectAsync(IPAddress.Loopback, ordered[inbound], ct);
                    await client.GetStream().WriteAsync(Encoding.ASCII.GetBytes($"GET / HTTP/1.1\r\nHost: {name}\r\nConnection: close\r\n\r\n"), ct);
                }
                using var server = await tcp.AcceptTcpClientAsync(ct);
                if (gate.Owns(((IPEndPoint)server.Client.RemoteEndPoint!).Port, false) != viaGate) throw new Exception($"Wrong HTTP path for {name} mode {inbound}");
                if (inbound == -2)
                {
                    // Expect the real core to start TLS through the profile. Never install a test CA.
                    byte[] hello = new byte[1];
                    if (await server.GetStream().ReadAsync(hello, ct) != 1 || hello[0] != 22) throw new Exception("Missing TLS handshake");
                    server.Close();
                    try { await delay!; throw new Exception("False positive latency on TLS failure"); }
                    catch (System.Net.Http.HttpRequestException) { }
                    return;
                }
                using var reader = new StreamReader(server.GetStream());
                while (await reader.ReadLineAsync().WaitAsync(ct) is { Length: > 0 }) { }
                await Task.Delay(20, ct);
                await server.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"), ct);
                if (delay != null && await delay < 0) throw new Exception("No delay");
            }
            await HttpProbe(-1, "delay", true);
            await HttpProbe(-2, "VPN delay", true);
            await HttpProbe(3, "www.example.ru", false);
            await HttpProbe(3, "example.ru.test", true);
            await HttpProbe(3, "notru", true);
            await HttpProbe(4, "example.ru", true);
            await HttpProbe(4, "example.test", false);
            await sw.Change(first, ""); await Echo(0, false);
            await sw.Change(first, net.Id); await Echo(0, true);
            await Echo(5, false);
            using var held=new TcpClient(AddressFamily.InterNetwork);
            using var deadline=new CancellationTokenSource(42000);
            await held.ConnectAsync(IPAddress.Loopback,ordered[1],deadline.Token);
            await held.GetStream().WriteAsync(new byte[]{1},deadline.Token);
            using var persistent=await tcp.AcceptTcpClientAsync(deadline.Token);
            var tick=new byte[1];
            await persistent.GetStream().ReadExactlyAsync(tick,deadline.Token);
            if(tick[0]!=1) throw new Exception("Initial connection");
            var me=Environment.ProcessPath!;
            if (!sw.IsLate(me)) throw new Exception("Expected new process");
            await sw.Change(me, net.Id);
            await Task.Delay(1800);
            await Echo(5,true); await Echo(1,false);
            await sw.Change(me,"");
            await Task.Delay(1800);
            await Echo(5,false);
            // Start a real helper outside the test application's directory. No
            // pre-discovery or static helper path is supplied to the engine.
            var curl=Path.Combine(Environment.SystemDirectory,"curl.exe");
            async Task ChildProbe(bool viaGate)
            {
                var probeInfo=new ProcessStartInfo(curl){UseShellExecute=false,CreateNoWindow=true};
                foreach(var arg in new[]{"-q","--noproxy","*","-s","--max-time","5","-o","NUL",$"http://127.0.0.1:{ordered[5]}/"})probeInfo.ArgumentList.Add(arg);
                using var helper=Process.Start(probeInfo)!;
                using var peer=await tcp.AcceptTcpClientAsync(deadline.Token);
                if(gate.Owns(((IPEndPoint)peer.Client.RemoteEndPoint!).Port,false)!=viaGate)throw new Exception("Child wrong route");
                using var reader=new StreamReader(peer.GetStream());
                while(await reader.ReadLineAsync().WaitAsync(deadline.Token) is {Length:>0}){}
                var active=Board.Observed(await sw.Connections(),plan).FirstOrDefault(x=>x.Pid==helper.Id);
                if(!string.Equals(active.File,curl,StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(active.Parent,viaGate?me:"",StringComparison.OrdinalIgnoreCase) ||
                    active.Route!=(viaGate?net.Id:"direct"))throw new Exception("Unexpected live child metadata "+active);
                await peer.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 204 No Content\r\nConnection: close\r\n\r\n"),deadline.Token);
                await helper.WaitForExitAsync(deadline.Token);
                if(helper.ExitCode!=0) throw new Exception("Child probe failed");
            }
            plan.Routes[me]=new(net.Id,false);
            await sw.Change(me,net.Id);
            await Task.Delay(1800);
            await ChildProbe(true);
            plan.Sites[me]=new(1,new[]{"example.org"},false);
            sw.RefreshFamilies(plan);
            await Task.Delay(1500);
            await HttpProbe(5,"api.example.org",false);
            await HttpProbe(5,"other.test",true);
            await HttpProbe(5,"notexample.org",true);
            plan.Sites[me]=new(2,new[]{"example.org"},false);
            sw.RefreshFamilies(plan);
            await Task.Delay(1500);
            await HttpProbe(5,"example.org",true);
            await HttpProbe(5,"other.test",false);
            plan.Routes[me]=new(net.Id,true);
            sw.RefreshFamilies(plan);
            await Task.Delay(1500);
            await HttpProbe(5,"other.test",true);
            plan.Routes[me]=new(net.Id,false);
            plan.Sites.Remove(me);
            sw.RefreshFamilies(plan);
            plan.Separate.Add(curl);
            sw.RefreshFamilies(plan);
            await Task.Delay(300);
            await ChildProbe(false);
            await Echo(5,true); await Echo(1,false);
            await held.GetStream().WriteAsync(new byte[]{2},deadline.Token);
            await persistent.GetStream().ReadExactlyAsync(tick,deadline.Token);
            if(tick[0]!=2 || child.HasExited) throw new Exception("Connection interrupted during live assignment");
            gate.Disable(); await Echo(1, false);
            using var denied = new TcpClient(); await denied.ConnectAsync(IPAddress.Loopback, ordered[0]);
            try { await denied.GetStream().WriteAsync(new byte[] { 1, 2 }); }
            catch (IOException ex) when (ex.InnerException is SocketException { SocketErrorCode: SocketError.ConnectionReset }) { }
            await Task.Delay(300); if (tcp.Pending()) throw new Exception("direct fallback on disabled gate");
        }
        catch (Exception e) { throw new Exception("loopback " + gate.Diagnostic, e); }
        finally { tcp.Stop(); if (!child.HasExited) child.Kill(); child.WaitForExit(); }
    }
}
