using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Text.Json.Nodes;

// SIO_ACQUIRE_PORT_RESERVATION. Windows releases the range with the owning socket.
// The token is private to this process. No changes to the persistent port table.
sealed class PortLease : IDisposable
{
    readonly Socket owner;
    readonly bool udp;
    readonly byte[] token;
    public readonly int First, Last;
    public PortLease(bool udp, ushort count)
    {
        this.udp = udp;
        owner = Make(AddressFamily.InterNetworkV6);
        try
        {
            owner.DualMode = true;
            var input = new byte[4]; BinaryPrimitives.WriteUInt16LittleEndian(input.AsSpan(2), count);
            var result = new byte[16];
            if (owner.IOControl(unchecked((int)0x98000064), input, result) != 16) throw new IOException("Windows не выделила порты.");
            First = BinaryPrimitives.ReadUInt16BigEndian(result);
            Last = First + count - 1;
            if (First == 0 || Last > 65535 || BinaryPrimitives.ReadUInt16LittleEndian(result.AsSpan(2)) != count) throw new IOException("Некорректный диапазон портов.");
            token = result[8..];
        }
        catch { owner.Dispose(); throw; }
    }
    Socket Make(AddressFamily af) => new(af, udp ? SocketType.Dgram : SocketType.Stream, udp ? ProtocolType.Udp : ProtocolType.Tcp);
    public Socket Bind(AddressFamily af, int index)
    {
        var s = Make(af);
        try
        {
            bool v4 = af == AddressFamily.InterNetwork;
            s.ExclusiveAddressUse = true;
            if (index > 0) s.SetSocketOption(v4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6, (SocketOptionName)31, v4 ? IPAddress.HostToNetworkOrder(index) : index);
            s.IOControl(unchecked((int)0x98000066), token, null);
            s.Bind(new IPEndPoint(v4 ? IPAddress.Any : IPAddress.IPv6Any, 0));
            int port = ((IPEndPoint)s.LocalEndPoint!).Port;
            if (port < First || port > Last) throw new IOException("Выход за границы резерва.");
            return s;
        }
        catch { s.Dispose(); throw; }
    }
    public string Match(string field) => "(" + field + ">=" + First + " and " + field + "<=" + Last + ")";
    public void Dispose() => owner.Dispose();
}

sealed class ZapGate : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, 0);
    readonly string password = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    readonly CancellationTokenSource life = new();
    readonly int v4, v6;
    readonly bool test;
    PortLease? tcp, udp;
    CancellationTokenSource? active;
    int port;
    int pid;
    [DllImport("iphlpapi.dll")] static extern int GetBestInterfaceEx(byte[] address, out int index);
    [DllImport("iphlpapi.dll")] static extern int GetExtendedUdpTable(IntPtr data, ref int length, bool sort, int family, int type, int reserved);
    static int DefaultIndex(string ip)
    {
        var a = new IPEndPoint(IPAddress.Parse(ip), 0).Serialize();
        byte[] buf = new byte[a.Size]; for (int i = 0; i < buf.Length; i++) buf[i] = a[i];
        return GetBestInterfaceEx(buf, out int index) == 0 ? index : 0;
    }
    public ZapGate(bool test = false)
    {
        this.test = test;
        // Only a local routing-table lookup, before the iZolate adapter exists.
        if (test) { v4 = DefaultIndex("127.0.0.1"); } else { v4 = DefaultIndex("1.1.1.1"); v6 = DefaultIndex("2606:4700:4700::1111"); }
        listener.ExclusiveAddressUse = true; listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _ = Serve();
    }
    public JsonObject Outbound() => new() { ["type"] = "socks", ["server"] = "127.0.0.1", ["server_port"] = port, ["version"] = "5", ["username"] = "iz", ["password"] = password };
    public async Task<int> ProbeYoutube(int localTestPort = 0)
    {
        if (test != (localTestPort > 0) || active == null) throw new InvalidOperationException();
        var target = test ? $"http://localhost:{localTestPort}/generate_204" : "https://www.youtube.com/generate_204";
        var proxy = new WebProxy(new Uri($"socks5://127.0.0.1:{port}")) { Credentials = new NetworkCredential("iz", password) };
        using var http = new HttpClient(new SocketsHttpHandler { Proxy = proxy, UseProxy = true, AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(9) };
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var response = await http.GetAsync(target, HttpCompletionOption.ResponseHeadersRead);
        if (response.StatusCode != HttpStatusCode.NoContent) throw new IOException($"YouTube вернул HTTP {(int)response.StatusCode} вместо 204. Проверь профиль и возможную страницу блокировки.");
        return (int)watch.ElapsedMilliseconds;
    }
    public string Reserve()
    {
        if (!test && v4 <= 0 && v6 <= 0) throw new IOException("Не найден исходный сетевой интерфейс.");
        if (tcp != null || udp != null) throw new IOException("Порты уже зарезервированы.");
        try
        {
            tcp = new(false, (ushort)(test ? 16 : 512)); udp = new(true, (ushort)(test ? 16 : 128));
            string Scope(bool outbound)
            {
                string key = outbound ? ".SrcPort" : ".DstPort";
                return "(" + (outbound ? "outbound" : "inbound") + " and ((tcp and " + tcp.Match("tcp" + key) + ") or (udp and " + udp.Match("udp" + key) + ")))";
            }
            var nic = new List<string>();
            if (v4 > 0 || test) nic.Add("(ip and ifIdx==" + (test ? 1 : v4) + ")");
            if (v6 > 0) nic.Add("(ipv6 and ifIdx==" + v6 + ")");
            return "(!loopback and (" + string.Join(" or ", nic) + ") and (" + Scope(true) + " or " + Scope(false) + "))";
        }
        catch { Release(); throw; }
    }
    internal long DomainCount => Interlocked.Read(ref domains);
    internal string? Diagnostic;
    long tcpCount, udpCount, domains, failures;
    volatile string? lastProblem;
    public string Summary()
    {
        return $"Запрет 2   ·   TCP-соединения {Interlocked.Read(ref tcpCount)}   ·   UDP-пакеты {Interlocked.Read(ref udpCount)}" +
        $"\nДоменные запросы {Interlocked.Read(ref domains)}   ·   Ошибки {Interlocked.Read(ref failures)}" +
        (lastProblem == null ? "" : "\nПоследняя ошибка — " + lastProblem);
    }
    void Problem(string message) { Interlocked.Increment(ref failures); lastProblem = message; }
    async Task<IPAddress> Resolve(byte type, byte[] address, CancellationToken cancel)
    {
        if (type != 3) return new IPAddress(address);
        var host = Encoding.ASCII.GetString(address);
        if (IPAddress.TryParse(host, out var literal)) return literal;
        if (Uri.CheckHostName(host) != UriHostNameType.Dns) throw new FormatException("Invalid host");
        Interlocked.Increment(ref domains);
        if (test) return host == "localhost" ? IPAddress.Loopback : throw new IOException("Unexpected test host: " + host);
        var answers = await Dns.GetHostAddressesAsync(host, cancel);
        foreach (var af in new[] { AddressFamily.InterNetwork, AddressFamily.InterNetworkV6 })
        {
            if ((af == AddressFamily.InterNetwork ? v4 : v6) <= 0) continue;
            foreach (var ip in answers) if (ip.AddressFamily == af && !IPAddress.IsLoopback(ip) && !ip.IsIPv6LinkLocal) return ip;
        }
        throw new SocketException((int)SocketError.HostUnreachable);
    }
    internal bool Owns(int p, bool datagram) { var r = (datagram ? udp : tcp)!; return p >= r.First && p <= r.Last; }
    public void Enable(int processId)
    {
        if (tcp == null || udp == null || processId <= 0) throw new InvalidOperationException();
        tcpCount = udpCount = domains = failures = 0; lastProblem = null; pid = processId; active = new CancellationTokenSource();
    }
    public void Disable() { var old = Interlocked.Exchange(ref active, null); old?.Cancel(); old?.Dispose(); }
    public void Release() { Disable(); tcp?.Dispose(); udp?.Dispose(); tcp = udp = null; }
    public void Dispose() { life.Cancel(); listener.Stop(); Release(); life.Dispose(); }
    async Task Serve()
    {
        try
        {
            while (!life.IsCancellationRequested)
            {
                var c = await listener.AcceptTcpClientAsync(life.Token).ConfigureAwait(false);
                var state = Volatile.Read(ref active);
                if (state == null) { c.Dispose(); continue; }
                try { _ = Handle(c, state.Token); } catch (ObjectDisposedException) { c.Dispose(); }
            }
        }
        catch (Exception) when (life.IsCancellationRequested) { }
    }
    static async Task<byte[]> Read(Stream stream, int length, CancellationToken cancel)
    {
        byte[] data = new byte[length];
        for (int i = 0; i < length;) { int n = await stream.ReadAsync(data.AsMemory(i), cancel); if (n == 0) throw new EndOfStreamException(); i += n; }
        return data;
    }
    Socket Open(IPEndPoint remote, bool datagram)
    {
        int index = remote.AddressFamily == AddressFamily.InterNetwork ? v4 : v6;
        if (test ? !IPAddress.IsLoopback(remote.Address) : index <= 0 || IPAddress.IsLoopback(remote.Address)) throw new IOException();
        return (datagram ? udp : tcp)!.Bind(remote.AddressFamily, index);
    }
    async Task Handle(TcpClient client, CancellationToken stop)
    {
        using (client) using (var cancel = CancellationTokenSource.CreateLinkedTokenSource(stop))
        {
            try
            {
                cancel.CancelAfter(10000); var ct = cancel.Token;
                using var close = ct.Register(client.Dispose);
                var stream = client.GetStream();
                var hello = await Read(stream, 2, ct);
                if (hello[0] != 5 || Array.IndexOf(await Read(stream, hello[1], ct), (byte)2) < 0) return;
                await stream.WriteAsync(new byte[] { 5, 2 }, ct);
                var auth = await Read(stream, 2, ct);
                if (auth[0] != 1 || Encoding.ASCII.GetString(await Read(stream, auth[1], ct)) != "iz") return;
                var len = await Read(stream, 1, ct);
                if (!CryptographicOperations.FixedTimeEquals(await Read(stream, len[0], ct), Encoding.ASCII.GetBytes(password))) return;
                await stream.WriteAsync(new byte[] { 1, 0 }, ct);
                var header = await Read(stream, 4, ct);
                if (header[0] != 5 || header[2] != 0 || header[3] is not (1 or 3 or 4)) return;
                int size = header[3] == 3 ? (await Read(stream, 1, ct))[0] : header[3] == 1 ? 4 : 16;
                var address = await Resolve(header[3], await Read(stream, size, ct), ct);
                var remote = new IPEndPoint(address, BinaryPrimitives.ReadUInt16BigEndian(await Read(stream, 2, ct)));
                byte[] reply = { 5, 0, 0, 1, 127, 0, 0, 1, 0, 0 };
                if (header[1] == 1)
                {
                    using var socket = Open(remote, false);
                    await socket.ConnectAsync(remote, ct); Interlocked.Increment(ref tcpCount);
                    cancel.CancelAfter(Timeout.Infinite);
                    using var up = new NetworkStream(socket);
                    await stream.WriteAsync(reply, ct);
                    var a = stream.CopyToAsync(up, ct); var b = up.CopyToAsync(stream, ct);
                    if (await Task.WhenAny(a, b) == a && a.IsCompletedSuccessfully)
                    {
                        socket.Shutdown(SocketShutdown.Send); cancel.CancelAfter(30000); await b;
                    }
                }
                else if (header[1] == 3)
                {
                    using var local = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
                    BinaryPrimitives.WriteUInt16BigEndian(reply.AsSpan(8), (ushort)((IPEndPoint)local.Client.LocalEndPoint!).Port);
                    await stream.WriteAsync(reply, ct);
                    cancel.CancelAfter(Timeout.Infinite);
                    var closed = stream.ReadAsync(new byte[1].AsMemory(), ct).AsTask();
                    var pump = Pump(local, ct);
                    await Task.WhenAny(closed, pump); cancel.Cancel();
                    try { await pump; } catch (Exception ex) { if (test) Diagnostic = ex.ToString(); if (ex is SocketException se) Problem("UDP · " + se.SocketErrorCode); }
                }
            }
            catch (Exception e)
            {
                if (test) Diagnostic = e.ToString();
                if (!stop.IsCancellationRequested && e is not EndOfStreamException)
                {
                    if (e is SocketException se) Problem("Сокет · " + se.SocketErrorCode);
                    else if (cancel.IsCancellationRequested) Problem("Истекло время подключения");
                    else if (e is IOException io && io.InnerException == null) Problem("Нет подходящего исходящего интерфейса");
                }/* Deny this flow. Never retry through direct. */
            }
            finally { cancel.Cancel(); }
        }
    }
    // A SOCKS UDP datagram is accepted only from the local sing-box owning the control association.
    bool Sender(int port, int process)
    {
        bool found = false;
        foreach (var af in new[] { 2, 23 })
        {
            int length = 0;
            int first = GetExtendedUdpTable(IntPtr.Zero, ref length, false, af, 1, 0);
            if (first != 122 || length < 4) { if (test) Diagnostic = $"table {first}"; return false; }
            var ptr = Marshal.AllocHGlobal(length);
            try
            {
                int code = GetExtendedUdpTable(ptr, ref length, false, af, 1, 0);
                if (code != 0) { if (test) Diagnostic = $"read {code}"; return false; }
                int count = Marshal.ReadInt32(ptr), size = af == 2 ? 12 : 28;
                if (count < 0 || count > (length - 4) / size) return false;
                for (int i = 0; i < count; i++)
                {
                    int pos = 4 + i * size + size - 8;
                    int candidate = (ushort)IPAddress.NetworkToHostOrder(Marshal.ReadInt16(ptr, pos));
                    if (candidate != port) continue;
                    if (Marshal.ReadInt32(ptr, pos + 4) != process) { if (test) Diagnostic = "port owned by another process"; return false; }
                    found = true;
                }
            }
            finally { Marshal.FreeHGlobal(ptr); }
        }
        if (!found && test) Diagnostic = "UDP pid absent";
        return found;
    }
    async Task Pump(UdpClient local, CancellationToken stop)
    {
        IPEndPoint? sender = null;
        var peers = new Dictionary<IPEndPoint, Socket>();
        try
        {
            while (!stop.IsCancellationRequested)
            {
                var next = await local.ReceiveAsync(stop);
                if (sender == null) { if (!Sender(next.RemoteEndPoint.Port, pid)) { Problem("Не определён владелец UDP-порта"); continue; } sender = next.RemoteEndPoint; }
                if (!sender.Equals(next.RemoteEndPoint)) continue;
                var buf = next.Buffer;
                if (buf.Length < 7 || buf[0] != 0 || buf[1] != 0 || buf[2] != 0 || buf[3] is not (1 or 3 or 4)) continue;
                int offset = buf[3] == 3 ? 5 : 4;
                int size = buf[3] == 3 ? buf[4] : buf[3] == 1 ? 4 : 16;
                int n = offset + size + 2;
                if (buf.Length < n) continue;
                IPAddress address;
                try { address = await Resolve(buf[3], buf[offset..(n - 2)], stop); }
                catch (SocketException ex) { Problem("DNS · " + ex.SocketErrorCode); continue; }
                var remote = new IPEndPoint(address, BinaryPrimitives.ReadUInt16BigEndian(buf.AsSpan(n - 2)));
                if (!peers.TryGetValue(remote, out var socket))
                {
                    if (peers.Count >= 64) continue;
                    socket = Open(remote, true); peers.Add(remote, socket);
                    socket.Connect(remote); _ = ReturnPackets(socket, local, sender, buf[..n], stop);
                }
                await socket.SendAsync(buf.AsMemory(n), SocketFlags.None, stop); Interlocked.Increment(ref udpCount);
            }
        }
        finally { foreach (var p in peers.Values) p.Dispose(); }
    }
    static async Task ReturnPackets(Socket socket, UdpClient local, IPEndPoint peer, byte[] header, CancellationToken ct)
    {
        try
        {
            var b = new byte[65536]; header.CopyTo(b, 0);
            while (!ct.IsCancellationRequested)
            {
                int len = await socket.ReceiveAsync(b.AsMemory(header.Length), SocketFlags.None, ct);
                await local.SendAsync(b.AsMemory(0, len + header.Length), peer, ct);
            }
        }
        catch (Exception) { }
    }
}
