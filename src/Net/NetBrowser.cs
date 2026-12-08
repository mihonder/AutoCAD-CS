using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace CadDustLab.Net;

/// <summary>
/// 局域网房间发现：主机在 27016 端口应答广播，客机广播扫描后列出可加入的 IP。
/// 探测包与应答包都是纯文本，方便用抓包工具直接看。
/// </summary>
internal static class NetBrowser
{
    internal const int DiscoveryPort = 27016;
    private const string Probe = "AUTOCADDISC1";
    private const string ReplyPrefix = "AUTOCADHOST1|";

    private static UdpClient? responder;
    private static UdpClient? scanner;
    private static volatile bool responding;
    private static volatile bool scanning;
    /// <summary>自定义房间名，随应答包发给扫描方；空则回退到机器名。</summary>
    private static volatile string advertiseName = "";

    /// <summary>本机广播的房间名（没填就用机器名）。</summary>
    internal static string AdvertiseName => advertiseName.Length > 0 ? advertiseName : Environment.MachineName;

    /// <summary>本端版本号，随房间应答一起广播；大厅行尾显示，方便确认两台机器是不是同一版本。</summary>
    internal static readonly string LocalVersion = VersionText(typeof(NetBrowser).Assembly);

    private static string VersionText(System.Reflection.Assembly asm)
    {
        var v = asm.GetName().Version;
        return v is null ? "" : "v" + v.Major + "." + v.Minor + "." + Math.Max(0, v.Build);
    }

    internal static readonly List<string> Hosts = new();
    internal static string State { get; private set; } = "idle";

    /// <summary>每个房间当前人数（应答包带回），加入前按它判断「玩家 / 观战是否已满」。</summary>
    private static readonly object countSync = new();
    private static readonly Dictionary<string, int> playerCounts = new();
    private static readonly Dictionary<string, int> watcherCounts = new();
    /// <summary>分阵营真人数量（房间名 → (CT, T)）。</summary>
    private static readonly Dictionary<string, (int ct, int t)> teamCounts = new();

    internal static int PlayersOf(string entry)
    {
        lock (countSync) return entry is not null && playerCounts.TryGetValue(entry, out int v) ? v : 0;
    }

    /// <summary>按房间名取分阵营真人数量（客机选阵营时用）。</summary>
    internal static bool TeamsOf(string roomName, out int ct, out int t)
    {
        ct = t = 0;
        if (string.IsNullOrEmpty(roomName)) return false;
        lock (countSync)
        {
            if (!teamCounts.TryGetValue(roomName, out var value)) return false;
            ct = value.ct; t = value.t;
            return true;
        }
    }

    internal static int WatchersOf(string entry)
    {
        lock (countSync) return entry is not null && watcherCounts.TryGetValue(entry, out int v) ? v : 0;
    }

    /// <summary>取本机局域网 IP：连一个外部地址让系统选路，不真正发包。</summary>
    internal static string LocalIp()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Connect("8.8.8.8", 80);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString() ?? "127.0.0.1";
        }
        catch { return "127.0.0.1"; }
    }

    internal static bool StartAdvertise(string? roomName = null)
    {
        if (roomName is not null) advertiseName = roomName.Trim();
        if (responding) return true;
        try
        {
            responder = new UdpClient(DiscoveryPort) { EnableBroadcast = true };
            responding = true;
            var thread = new Thread(RespondLoop) { IsBackground = true, Name = "lan-advertise" };
            thread.Start();
            State = "advertising";
            return true;
        }
        catch (Exception ex)
        {
            State = "advertise failed: " + ex.Message;
            try { responder?.Close(); } catch { }
            responder = null;
            responding = false;
            return false;
        }
    }

    private static void RespondLoop()
    {
        var client = responder;
        if (client is null) return;
        var endpoint = new IPEndPoint(IPAddress.Any, 0);
        while (responding)
        {
            try
            {
                var data = client.Receive(ref endpoint);
                if (data.Length < 4) continue;
                if (!Encoding.UTF8.GetString(data).StartsWith(Probe, StringComparison.Ordinal)) continue;
                // 应答包带房间名 + 当前玩家数 + 观战数 + 分阵营真人数量
                NetSession.HostTeamCounts(out int ctCount, out int tCount);
                string reply = ReplyPrefix + (advertiseName.Length > 0 ? advertiseName : Environment.MachineName)
                    + "|" + NetSession.HostPlayerCount + "|" + NetSession.HostWatcherCount
                    + "|" + ctCount + "|" + tCount + "|" + LocalVersion;
                var bytes = Encoding.UTF8.GetBytes(reply);
                client.Send(bytes, bytes.Length, endpoint);
            }
            catch { break; }
        }
        StopAdvertise();
    }

    internal static void StopAdvertise()
    {
        responding = false;
        try { responder?.Close(); } catch { }
        responder = null;
    }

    internal static void Scan()
    {
        if (scanning) return;
        Hosts.Clear();
        // teamCounts 不清空——每次扫描都清空会让阵营人数在 3 秒周期里闪成 0
        lock (countSync) { playerCounts.Clear(); watcherCounts.Clear(); }
        State = "scanning";
        scanning = true;
        try
        {
            scanner = new UdpClient { EnableBroadcast = true };
            var probe = Encoding.UTF8.GetBytes(Probe);
            scanner.Send(probe, probe.Length, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
            var thread = new Thread(ScanLoop) { IsBackground = true, Name = "lan-scan" };
            thread.Start();
        }
        catch (Exception ex)
        {
            State = "scan failed: " + ex.Message;
            scanning = false;
            try { scanner?.Close(); } catch { }
            scanner = null;
        }
    }

    private static void ScanLoop()
    {
        var client = scanner;
        if (client is null) return;
        var endpoint = new IPEndPoint(IPAddress.Any, 0);
        var deadline = DateTime.UtcNow.AddMilliseconds(1500);
        try { client.Client.ReceiveTimeout = 300; } catch { }
        while (scanning && DateTime.UtcNow < deadline)
        {
            try
            {
                var data = client.Receive(ref endpoint);
                string text = Encoding.UTF8.GetString(data);
                if (!text.StartsWith(ReplyPrefix, StringComparison.Ordinal)) continue;
                // 列表行显示「房间名 — IP」，同名主机（同型号机器）也能区分；
                // 人数放在行尾，只用于加入前判断，不影响 AddressOf / NameOf 解析
                string payload = text.Substring(ReplyPrefix.Length).Trim();
                string[] parts = payload.Split('|');
                string name = parts[0].Trim();
                int players = parts.Length > 1 && int.TryParse(parts[1], out int p) ? p : 0;
                int watchers = parts.Length > 2 && int.TryParse(parts[2], out int w) ? w : 0;
                int ctCount = parts.Length > 3 && int.TryParse(parts[3], out int c) ? c : 0;
                int tCount = parts.Length > 4 && int.TryParse(parts[4], out int tt) ? tt : 0;
                string ip = endpoint.Address.ToString();
                string version = parts.Length > 5 ? parts[5].Trim() : "";
                string entry = name.Length > 0 ? name + " — " + ip : ip;
                if (version.Length > 0) entry += "  " + version;
                if (!Hosts.Contains(entry)) Hosts.Add(entry);
                lock (countSync)
                {
                    playerCounts[entry] = players; watcherCounts[entry] = watchers;
                    teamCounts[name.Length > 0 ? name : ip] = (ctCount, tCount);
                }
            }
            catch (SocketException) { }
            catch { }
        }
        scanning = false;
        State = Hosts.Count > 0 ? "found " + Hosts.Count + " room(s)" : "no room found (check host and subnet)";
        try { client.Close(); } catch { }
        scanner = null;
    }

    internal static bool Busy => scanning;

    /// <summary>按主机 IP 回查扫描列表里的房间名；找不到返回空串。</summary>
    internal static string NameOfAddress(string ip)
    {
        if (ip.Length == 0) return "";
        List<string> list;
        lock (countSync) list = new List<string>(Hosts);
        foreach (var entry in list)
            if (AddressOf(entry) == ip) return NameOf(entry);
        return "";
    }

    /// <summary>把列表行「房间名 — IP  v1.1.0」还原成 IP，供 NetSession.Join 使用。</summary>
    internal static string AddressOf(string entry)
    {
        int at = entry.LastIndexOf(" — ", StringComparison.Ordinal);
        string tail = (at >= 0 ? entry.Substring(at + 3) : entry).Trim();
        // 行尾带了版本号（空格分隔），IP 只取第一段
        int space = tail.IndexOf(' ');
        return space > 0 ? tail.Substring(0, space) : tail;
    }

    /// <summary>把列表行「房间名 — IP」还原成房间名。</summary>
    internal static string NameOf(string entry)
    {
        int at = entry.LastIndexOf(" — ", StringComparison.Ordinal);
        return at >= 0 ? entry.Substring(0, at).Trim() : entry;
    }

    internal static string DescribeHosts()
    {
        if (Hosts.Count == 0) return "";
        var text = new StringBuilder();
        for (int i = 0; i < Hosts.Count && i < 9; i++)
        {
            if (i > 0) text.Append("    ");
            text.Append(i + 1).Append(") ").Append(Hosts[i]);
        }
        return text.ToString();
    }
}
