using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;

namespace CadDustLab.Net;

/// <summary>
/// 局域网会话（主机权威，多客机）：
///   主机 = 跑完整模拟（本地玩家 + 机器人），按 30 Hz 给每个客机单播快照；
///   客机 = 不跑模拟，只把输入 30 Hz 上行（观战只收快照、不发输入）。
/// 房间容量：10 名玩家（含主机，5v5）+ 2 名观战，共 12 人。
/// 客机 id 由主机分配：1..9 = 玩家（接管一个机器人），10..11 = 观战。
/// </summary>
internal static class NetSession
{
    internal const int DefaultPort = 27015;
    /// <summary>玩家位上限（含主机自己）：主机 + 9 个客机玩家 = 5v5。</summary>
    internal const int MaxPlayers = 10;
    /// <summary>观战位上限。</summary>
    internal const int MaxWatchers = 2;

    private const double InputInterval = 1.0 / 30;
    // 快照 30 Hz。主机模拟 tick 只有 30~33/s，50ms 限流会退化成「两个 tick 发一次」，
    // 改成 33ms 后能跟着每个 tick 发一帧；包体约 1.4KB，30Hz ≈ 43KB/s，局域网无压力
    private const double SnapshotInterval = 1.0 / 30;
    private const double PeerTimeout = 5;

    /// <summary>客机渲染快照时用的界面语言（主机侧的语言不会随快照过来）。</summary>
    internal static UiLanguage Language = UiLanguage.English;

    /// <summary>主机侧的单个客机：地址、最近收包时间、阵营、是否观战、接管的机器人。</summary>
    private sealed class Peer
    {
        public int Id;
        public IPEndPoint EndPoint = null!;
        public double LastSeen;
        public double Applied;
        public int Team = 255;
        public bool Watching;
        public int AssignedBot;
        public bool HasInput;
        public double Forward, Strafe, Yaw, Pitch;
        public bool Walk, Fire, Jump, Duck;
        /// <summary>客机按 R 的换弹意图（输入包 bit 16）。</summary>
        public bool Reload;
        /// <summary>客机右键开镜意图（输入包 bit 32）。</summary>
        public bool Aim;
        /// <summary>客机购买请求（Catalog 下标），由网络线程写入、主线程在 ApplyHostInputs 里消费。
        /// -5 = 没有请求。买弹药的合法动作码是 -1 / -2，不能拿 -1 当空值。</summary>
        public int BuyRequest = -5;
    }

    private static readonly object peerSync = new();
    private static readonly List<Peer> peers = new();

    /// <summary>客机自己选的阵营（0=CT 1=T 255=未选），随输入包上报，主机落到远端角色上。</summary>
    private static int remoteTeam = 255;
    private static int localTeam = 255;

    /// <summary>客机侧状态：主机分配的 id（0=还没分配）、是否观战、是否已收到开始指令。</summary>
    private static volatile int myId;
    private static volatile bool watching, started, rejected;
    private static double lastKeepAlive;

    /// <summary>客机在本局接管的是哪个机器人（0 = 还没分配 / 观战）。</summary>
    private static int assignedBot;

    /// <summary>客机：主机分配给自己接管的机器人 Id，0 表示还没开始或观战。</summary>
    internal static int AssignedBot => assignedBot;

    /// <summary>客机：本机是否以观战身份加入。</summary>
    internal static bool Watching => watching;

    /// <summary>客机：主机是否已发令开始对局（玩家和观战都会收到）。</summary>
    internal static bool Started => started;

    /// <summary>客机连的主机地址（主机侧为空），房间名丢失时用来回查扫描列表。</summary>
    internal static string PeerAddress => peer;

    /// <summary>客机：主机拒绝加入（房间已满）。</summary>
    internal static bool Rejected => rejected;

    /// <summary>主机：是否有玩家客机在线（观战不算）。</summary>
    internal static bool HasClient
    {
        get { lock (peerSync) { foreach (var p in peers) if (!p.Watching) return true; return false; } }
    }

    /// <summary>主机：是否有观战客机在线。</summary>
    internal static bool HasWatcher
    {
        get { lock (peerSync) { foreach (var p in peers) if (p.Watching) return true; return false; } }
    }

    /// <summary>主机：当前玩家数（含主机自己），用于房间发现应答。</summary>
    internal static int HostPlayerCount
    {
        get { lock (peerSync) { int n = 1; foreach (var p in peers) if (!p.Watching) n++; return n; } }
    }

    /// <summary>主机：当前观战人数。</summary>
    internal static int HostWatcherCount
    {
        get { lock (peerSync) { int n = 0; foreach (var p in peers) if (p.Watching) n++; return n; } }
    }

    /// <summary>主机本局阵营（255=还没选），只用于「分阵营真人数量」的统计。</summary>
    private static int hostTeam = 255;
    internal static void SetHostTeam(int team) { if (team <= 1) hostTeam = team; }

    /// <summary>主机：分阵营的真人数量（含主机自己）。0=CT 1=T。</summary>
    internal static void HostTeamCounts(out int ct, out int t)
    {
        lock (peerSync)
        {
            ct = hostTeam == 0 ? 1 : 0;
            t = hostTeam == 1 ? 1 : 0;
            foreach (var p in peers)
            {
                if (p.Watching) continue;
                if (p.Team == 0) ct++;
                else if (p.Team == 1) t++;
            }
        }
    }

    /// <summary>主机：某个客机选的阵营（兼容旧调用，取第一个玩家客机）。</summary>
    internal static int RemoteTeam
    {
        get { lock (peerSync) { foreach (var p in peers) if (!p.Watching) return p.Team; return 255; } }
    }

    /// <summary>客机自己选的阵营（0=CT 1=T 255=未选）。渲染队友标记时用它区分敌我。</summary>
    internal static int LocalTeamPick => localTeam;

    private static UdpClient? udp;
    private static Thread? receiver;
    private static volatile bool running;
    private static string peer = "";
    private static int peerPort = DefaultPort;
    private static double lastInputSent;
    /// <summary>被 30Hz 限流吃掉的开镜点击，下一包补发一次（否则偶发「按了没反应」）。</summary>
    private static bool pendingAim;
    private static int sendFailures;
    private static double lastSnapshotSent;
    private static volatile CombatSnapshot? latest;
    private static double lastPacketAt;
    /// <summary>首帧快照取证（主机发了多大、客机收到多大），联机一次各一条，方便查同步问题。</summary>
    private static int snapshotFrames;
    private static int badSnapshots;
    /// <summary>客机观战用。自己接管的机器人阵亡后，镜头按快照里的活人列表轮回切换（左右键）。</summary>
    private static int spectatorIndex;
    private static bool lastSpectateFire, lastSpectateAim;

    internal static bool IsHost { get; private set; }
    internal static bool IsClient { get; private set; }
    internal static bool IsActive => IsHost || IsClient;
    internal static string Status { get; private set; } = "not connected";
    internal static string LastError { get; private set; } = "";

    /// <summary>主机：绑定端口等客机。</summary>
    internal static bool StartHost(int port)
    {
        Leave();
        try
        {
            udp = new UdpClient(new IPEndPoint(IPAddress.Any, port));
            udp.Client.ReceiveTimeout = 500;
            IsHost = true;
            running = true;
            Status = "host: listening on port " + port;
            receiver = new Thread(ReceiveLoop) { IsBackground = true, Name = "lan-host" };
            receiver.Start();
            NetLog.Write("net: host listening " + port);
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            Status = "host failed: " + LastError;
            NetLog.Write("net: host failed " + LastError);
            Leave();
            return false;
        }
    }

    /// <summary>客机：连接主机 IP（默认按玩家加入）。</summary>
    internal static bool Join(string host, int port) => Join(host, port, false);

    /// <summary>客机：连接主机 IP。watch=true 表示观战（不占机器人位）。</summary>
    internal static bool Join(string host, int port, bool watch)
    {
        Leave();
        if (!IPAddress.TryParse(host, out _))
        {
            // 允许输入机器名：解析不到就报错，不做静默重试
            try { IPAddress.Parse(Dns.GetHostAddresses(host)[0].ToString()); }
            catch (Exception ex)
            {
                LastError = "unresolved address: " + host;
                Status = LastError;
                NetLog.Write("net: " + ex.Message);
                return false;
            }
        }
        try
        {
            udp = new UdpClient();
            udp.Connect(host, port);
            udp.Client.ReceiveTimeout = 500;
            peer = host;
            peerPort = port;
            IsClient = true;
            running = true;
            watching = watch;
            Status = (watch ? "client: spectator connect " : "client: connected ") + host + ":" + port;
            lastPacketAt = Now();
            receiver = new Thread(ReceiveLoop) { IsBackground = true, Name = "lan-client" };
            receiver.Start();
            Send(NetProtocol.PackJoin(watch));
            NetLog.Write("net: client connect " + host + ":" + port + (watch ? " (spectator)" : ""));
            return true;
        }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            Status = "connect failed: " + LastError;
            NetLog.Write("net: connect failed " + LastError);
            Leave();
            return false;
        }
    }

    internal static void Leave()
    {
        try
        {
            if (udp is not null && running)
            {
                try { udp.Send(NetProtocol.Bye(), 2); } catch { /* 对端可能已走 */ }
            }
        }
        catch { /* 忽略 */ }
        running = false;
        IsHost = false;
        IsClient = false;
        latest = null;
        matchLive = false;
        lock (peerSync) peers.Clear();
        myId = 0;
        watching = false;
        started = false;
        rejected = false;
        assignedBot = 0;
        remoteTeam = 255;
        localTeam = 255;
        spectatorIndex = 0;
        lastSpectateFire = lastSpectateAim = false;
        lastInputSent = 0;
        pendingAim = false;
        lastSnapshotSent = 0;
        lastKeepAlive = 0;
        snapshotFrames = 0;
        badSnapshots = 0;
        try { udp?.Close(); } catch { /* 忽略 */ }
        udp = null;
        receiver = null;
        Status = "not connected";
    }

    /// <summary>客机每帧调用：大厅 / 阵营面板 / 观战等待期间靠它保活（主机 5 秒收不到包会断开）。</summary>
    internal static void KeepAlive(int team = 255)
    {
        if (!IsClient || udp is null) return;
        if (team <= 1) localTeam = team;
        double now = Now();
        if (now - lastKeepAlive < .5) return;
        lastKeepAlive = now;
        Send(NetProtocol.PackJoin(watching, localTeam));
    }

    /// <summary>主机每帧调用：把每个客机的输入喂给 Combat（按 30 Hz 累加 dt）。</summary>
    internal static void ApplyHostInputs(Combat combat)
    {
        if (!IsHost) return;
        if (matchLive) BroadcastStart(combat);
        double now = Now();
        List<Peer> list;
        lock (peerSync) list = new List<Peer>(peers);
        foreach (var p in list)
        {
            // 5 秒没有任何包：判定客机掉线，解除机器人接管并把它移出房间
            if (now - p.LastSeen > PeerTimeout)
            {
                lock (peerSync) peers.Remove(p);
                combat.UnbindRemote(p.Id);
                Status = "host: client " + p.Id + " timed out";
                NetLog.Write("net: client " + p.Id + " timeout");
                continue;
            }
            if (p.Watching || !p.HasInput) continue;
            if (now - p.Applied < InputInterval) continue;
            double dt = Math.Min(InputInterval, now - p.Applied);
            p.Applied = now;
            // 客机中途换阵营——解绑原机器人，在目标阵营重新绑一个，并补发开始指令。
            // 目标阵营没有空闲机器人（已满）时退回原阵营，客机画面保持不变。
            if (p.Team <= 1 && matchLive && p.AssignedBot > 0)
            {
                var bound = combat.RemoteBot(p.Id);
                if (bound is not null && bound.IsCt != (p.Team == 0))
                {
                    int oldTeam = bound.IsCt ? 0 : 1;
                    combat.UnbindRemote(p.Id);
                    int next = combat.BindRemote(p.Id, p.Team);
                    if (next == 0) next = combat.BindRemote(p.Id, oldTeam);
                    p.AssignedBot = next;
                    SendTo(p.EndPoint, NetProtocol.PackStart(next));
                    NetLog.Write("net: client " + p.Id + " switch to " + (p.Team == 0 ? "CT" : "T") + " bot " + next);
                }
            }
            // 客机选了阵营就按它的选择设队伍（0=CT 1=T）；没选则保持默认分配
            else if (p.Team <= 1) combat.RemoteFor(p.Id).IsCt = p.Team == 0;
            combat.ApplyRemote(p.Id, p.Forward, p.Strafe, p.Walk, p.Yaw, p.Pitch, p.Fire, p.Jump, p.Duck, dt, p.Reload, p.Aim);
            p.Aim = false;
            // 客机购买请求在主线程消费（Combat 只能在游戏 Tick 里动）
            if (p.BuyRequest >= -4)
            {
                combat.RemoteBuy(p.Id, p.BuyRequest);
                p.BuyRequest = -5;
            }
        }
    }

    /// <summary>客机每帧调用：把输入上行（30 Hz 限流）。team 为阵营面板选的值，0=CT 1=T 255=未选。</summary>
    internal static void SendInput(GameInput keys, double yaw, double pitch, int team = 255, bool reload = false)
    {
        if (!IsClient || udp is null || watching) return;
        if (team <= 1) localTeam = team;
        double now = Now();
        // 开镜点击被限流挡下时先记着，下一包补发（keys.Aim 每次点击只真一帧）
        if (now - lastInputSent < InputInterval) { if (keys.Aim) pendingAim = true; return; }
        lastInputSent = now;
        bool aimNow = keys.Aim || pendingAim;
        pendingAim = false;
        // 封包 / 发送出问题不能把整局打死（异常冒到 Tick 会直接结束游戏）
        try
        {
            byte[] packet = NetProtocol.PackInput(myId,
                keys.Forward, keys.Strafe, yaw, pitch,
                keys.Walk, keys.Fire, keys.Jump, keys.Duck, team, reload, aimNow);
            Send(packet);
        }
        catch (Exception ex)
        {
            if (sendFailures++ == 0)
                NetLog.Write("net: send input failed " + ex.GetType().Name + ": " + ex.Message);
        }
    }

    /// <summary>
    /// 客机：申请换阵营（0=CT 1=T）。立刻补发一个握手/保活包，主机收到后按新阵营重新分配机器人；
    /// 不等 0.5 秒的保活周期，换边是点一下就要看到反应的。
    /// </summary>
    internal static void RequestTeam(int team)
    {
        if (team > 1) return;
        localTeam = team;
        if (!IsClient || udp is null || watching) return;
        try { Send(NetProtocol.PackJoin(watching, localTeam)); }
        catch (Exception ex) { NetLog.Write("net: team packet failed " + ex.GetType().Name); }
        lastKeepAlive = Now();
        NetLog.Write("net: client requests team " + (team == 0 ? "CT" : "T"));
    }

    /// <summary>
    /// 客机：请求一个购买动作。code &gt;= 0 = Catalog 下标买枪；
    /// -1 主武器弹药；-2 手枪弹药；-3 防弹衣；-4 再次购买上次的枪。
    /// 这里先做范围校验（坏值不上网），主机侧 Combat.RemoteBuy 还会再校验一次。
    /// </summary>
    internal static void RequestBuy(int code)
    {
        if (!IsClient || udp is null || watching) return;
        if (code < -4 || code >= Combat.Catalog.Length) return;
        try { Send(NetProtocol.PackBuy(code)); }
        catch (Exception ex) { NetLog.Write("net: buy request failed " + ex.GetType().Name); return; }
        NetLog.Write("net: client buy " + (code >= 0 ? Combat.Catalog[code].Id : "action " + code));
    }

    private static double lastFreezeLog = -1;

    /// <summary>主机每帧调用：把每个客机自己的快照 30 Hz 单播出去（观战发世界快照）。</summary>
    internal static void Publish(Combat combat)
    {
        if (!IsHost || udp is null) return;
        double now = Now();
        if (now - lastSnapshotSent < SnapshotInterval) return;
        lastSnapshotSent = now;
        Peer[] list;
        lock (peerSync) list = new List<Peer>(peers).ToArray();
        foreach (var p in list)
        {
            try
            {
                // 观战发世界快照（主机自己的生死不能影响观战画面，固定成「活着」的 HUD）
                var snapshot = p.Watching
                    ? combat.Snapshot(true) with { Dead = false, Health = 100, Menu = -1, Ammo = 0, Money = 0 }
                    : combat.SnapshotFor(p.Id);
                byte[] packet = NetProtocol.PackSnapshot(NetWire.From(snapshot));
                if (now - lastFreezeLog >= .5 && snapshot.Freeze > 0)
                {
                    lastFreezeLog = now;
                    NetLog.Write($"sys: host freeze={snapshot.Freeze:0.00} round={snapshot.Round}");
                }
                if (snapshotFrames == 0)
                    NetLog.Write("net: host first snapshot " + packet.Length + " bytes, actor=" + snapshot.Actors.Length
                        + (p.Watching ? " (spectator)" : " (player id " + p.Id + ")"));
                udp.Send(packet, packet.Length, p.EndPoint);
                perfBytes += packet.Length;
                perfBytesN++;
            }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                NetLog.Write("net: snapshot send failed " + LastError);
            }
        }
        if (list.Length > 0) { snapshotFrames++; perfHostSnaps++; perfHadPeer = true; }
    }

    /// <summary>主机开局：给每个玩家客机绑定一个同队机器人并下发开始指令；观战下发 botId=0。</summary>
    internal static void StartMatch(Combat combat)
    {
        if (!IsHost || udp is null) return;
        Peer[] list;
        lock (peerSync) list = new List<Peer>(peers).ToArray();
        foreach (var p in list)
        {
            int botId = 0;
            if (!p.Watching)
            {
                // 没选阵营的默认给主机对面的队伍，避免开局后客机没有身体
                int team = p.Team <= 1 ? p.Team : combat.PlayerTeam == Team.CT ? 1 : 0;
                botId = combat.BindRemote(p.Id, team);
            }
            p.AssignedBot = botId;
            SendTo(p.EndPoint, NetProtocol.PackStart(botId));
            NetLog.Write("net: start -> client " + p.Id + (p.Watching ? " (spectator)" : " bot " + botId));
        }
        matchLive = true; lastStartBroadcast = 0;
        Status = "host: match started";
    }

    // 开局指令是 UDP 单发，丢一个包客机就永远停在「等待房主开始」。
    // 所以开局后每秒重发一次，并给开局后才连上来的客机补绑机器人。
    private static bool matchLive;
    private static double lastStartBroadcast;

    private static void BroadcastStart(Combat combat)
    {
        if (udp is null) return;
        double now = Now();
        if (now - lastStartBroadcast < 1) return;
        lastStartBroadcast = now;
        List<Peer> list;
        lock (peerSync) list = new List<Peer>(peers);
        foreach (var p in list)
        {
            if (!p.Watching && p.AssignedBot == 0)
            {
                int team = p.Team <= 1 ? p.Team : combat.PlayerTeam == Team.CT ? 1 : 0;
                p.AssignedBot = combat.BindRemote(p.Id, team);
                NetLog.Write("net: late start -> client " + p.Id + " bot " + p.AssignedBot);
            }
            SendTo(p.EndPoint, NetProtocol.PackStart(p.Watching ? 0 : p.AssignedBot));
        }
    }

    /// <summary>客机：返回最近收到的快照（渲染用），主机返回 null。</summary>
    internal static CombatSnapshot? RenderSnapshot()
    {
        if (!IsClient) return null;
        return latest;
    }

    /// <summary>客机：取主机快照里指定玩家的眼位，用于镜头跟随。角色已倒地时返回 null，
    /// 让镜头改走观战视角（否则客机阵亡后镜头会钉在尸体上不动）。</summary>
    internal static V? RemoteEye(int id)
    {
        var snapshot = latest;
        if (snapshot is null) return null;
        foreach (var actor in snapshot.Actors)
        {
            if (actor.Id != id) continue;
            if (actor.Fall >= .95) return null;
            return actor.Eye;
        }
        return null;
    }

    /// <summary>客机：自己接管的那具身体在快照里的真实阵营（0=CT 1=T 255=未知/观战）。
    /// 客机本地没有权威阵营：没选阵营时主机按「主机对面」分配，所以 HUD 必须用快照里的真实阵营，
    /// 否则会出现「显示和主机同阵营、实际出生在敌方、被主机方机器人打」。</summary>
    internal static int OwnTeam
    {
        get
        {
            var snapshot = latest;
            if (!IsClient || snapshot is null || assignedBot <= 0) return 255;
            foreach (var actor in snapshot.Actors)
                if (actor.Id == assignedBot) return actor.IsCt ? 0 : 1;
            return 255;
        }
    }

    /// <summary>客机取证：镜头附近 range 内还有哪些人（用来定位「有人站在身上导致穿模」）。</summary>
    internal static string NearbyText(V eye, double range)
    {
        var snapshot = latest;
        if (snapshot is null) return "";
        var text = new System.Text.StringBuilder();
        int count = 0;
        foreach (var actor in snapshot.Actors)
        {
            if (actor.Id == assignedBot || actor.Fall >= .95) continue;
            double d = (actor.Eye - eye).Length;
            if (d > range) continue;
            if (count == 0) text.Append("net: actor near camera ");
            text.Append($"[{(actor.IsCt ? "CT" : "T")} {actor.Id} d={d:0}] ");
            count++;
        }
        // 附近没人时返回空串，调用方只在有人时写日志，避免每秒刷屏
        return count == 0 ? "" : text.ToString();
    }

    /// <summary>客机观战切人：左右键各切一个活人。只在客机、且当前处于观战镜头时生效。</summary>
    internal static void SpectatorInput(bool fire, bool aim)
    {
        if (IsClient)
        {
            if (fire && !lastSpectateFire) spectatorIndex++;
            if (aim && !lastSpectateAim) spectatorIndex--;
            if (spectatorIndex < 0 || spectatorIndex > 64) spectatorIndex = 0;
        }
        lastSpectateFire = fire;
        lastSpectateAim = aim;
    }

    /// <summary>客机：当前是否在用观战镜头（自己接管的机器人没有，或者已经阵亡）。</summary>
    internal static bool Spectating
    {
        get
        {
            var snapshot = latest;
            if (!IsClient || snapshot is null) return false;
            int own = assignedBot;
            if (own <= 0) return true;
            return RemoteEye(own) is null;
        }
    }

    /// <summary>观战镜头：跟快照里的活人，机位退到它身后上方。
    /// 同时把「被跟随者的眼位」一起带出去，调用方需要用场景做一次遮挡收缩，
    /// 否则贴着墙的机器人会让镜头直接退进墙体。</summary>
    internal static bool TrySpectatorView(out V eye, out V anchor, out double yaw)
    {
        var snapshot = latest;
        eye = default;
        anchor = default;
        yaw = 0;
        if (snapshot is null) return false;
        int index = 0, total = 0;
        foreach (var actor in snapshot.Actors)
            if (actor.Fall < .95) total++;
        if (total == 0) return false;
        if (spectatorIndex < 0) spectatorIndex = 0;
        spectatorIndex %= total;
        foreach (var actor in snapshot.Actors)
        {
            if (actor.Fall >= .95) continue;
            if (index++ != spectatorIndex) continue;
            yaw = actor.Heading;
            anchor = actor.Eye;
            eye = actor.Eye - new V(Math.Sin(yaw), Math.Cos(yaw), 0) * 140 + new V(0, 0, 30);
            return true;
        }
        return false;
    }

    internal static string Describe()
    {
        if (!IsActive) return "not connected. usage: CS16LAN HOST | CS16LAN JOIN <ip> [port]";
        return Status
               + (LastError.Length > 0 ? " (last error: " + LastError + ")" : "")
               + (IsClient && Now() - lastPacketAt > 5 ? " (no snapshot for 5s)" : "");
    }

    private static bool SameEndPoint(IPEndPoint a, IPEndPoint b)
        => a.Port == b.Port && a.Address.Equals(b.Address);

    /// <summary>主机：按地址登记 / 找回客机；房间满时返回 null（调用方回 Welcome 0 拒绝）。</summary>
    private static Peer? RegisterPeer(IPEndPoint from, bool watch)
    {
        double now = Now();
        lock (peerSync)
        {
            foreach (var p in peers)
                if (SameEndPoint(p.EndPoint, from)) { p.LastSeen = now; return p; }

            if (watch)
            {
                if (peers.Count(x => x.Watching) >= MaxWatchers) return null;
            }
            else if (1 + peers.Count(x => !x.Watching) >= MaxPlayers) return null;

            int id = watch ? NextId(10, 10 + MaxWatchers) : NextId(1, MaxPlayers);
            if (id == 0) return null;
            var peer = new Peer
            {
                Id = id,
                EndPoint = new IPEndPoint(from.Address, from.Port),
                LastSeen = now,
                Applied = now,
                Watching = watch,
            };
            peers.Add(peer);
            NetLog.Write("net: client joined id=" + id + (watch ? " (spectator)" : " (player)") + " from " + peer.EndPoint);
            return peer;
        }
    }

    private static int NextId(int from, int to)
    {
        for (int id = from; id < to; id++)
        {
            bool used = false;
            foreach (var p in peers) if (p.Id == id) { used = true; break; }
            if (!used) return id;
        }
        return 0;
    }

    private static void ReceiveLoop()
    {
        var client = udp;
        while (running && client is not null)
        {
            try
            {
                IPEndPoint from = new(IPAddress.Any, 0);
                byte[] data = client.Receive(ref from);
                if (data.Length == 0) continue;
                var fromPoint = new IPEndPoint(from.Address, from.Port);
                if (NetProtocol.IsBye(data, data.Length))
                {
                    if (IsHost)
                    {
                        // 立刻过期：下一帧 ApplyHostInputs 会解除机器人接管并把它移出房间
                        lock (peerSync)
                            foreach (var p in peers)
                                if (SameEndPoint(p.EndPoint, fromPoint)) p.LastSeen = -1000;
                        Status = "host: client left";
                    }
                    continue;
                }
                if (IsHost)
                {
                    // 客机握手 / 保活：登记房间，回分配到的 id（0 = 房间已满）
                    if (NetProtocol.TryUnpackJoin(data, data.Length, out bool watch, out int joinTeam))
                    {
                        var joined = RegisterPeer(fromPoint, watch);
                        if (joined is not null && !joined.Watching && joinTeam <= 1) joined.Team = joinTeam;
                        SendTo(fromPoint, NetProtocol.PackWelcome(joined?.Id ?? 0));
                        if (joined is null)
                        {
                            Status = "host: room full, join rejected";
                            NetLog.Write("net: room full, reject " + fromPoint);
                        }
                        else
                        {
                            remoteTeam = joined.Watching ? 255 : joined.Team;
                            Status = "host: client joined (id " + joined.Id + (joined.Watching ? " spectator" : "") + ")";
                        }
                        continue;
                    }
                    if (NetProtocol.TryUnpackInput(data, data.Length,
                        out _, out double fwd, out double strafe, out double yaw, out double pitch,
                        out bool walk, out bool fire, out bool jump, out bool duck))
                    {
                        // 老客机可能不发握手包：按地址补登记
                        var peerState = RegisterPeer(fromPoint, false);
                        if (peerState is null || peerState.Watching) continue;
                        peerState.LastSeen = Now();
                        peerState.Team = NetProtocol.TeamOf(data, data.Length);
                        peerState.Forward = fwd; peerState.Strafe = strafe;
                        peerState.Yaw = yaw; peerState.Pitch = pitch;
                        peerState.Walk = walk; peerState.Fire = fire;
                        peerState.Jump = jump; peerState.Duck = duck;
                        peerState.Reload = NetProtocol.ReloadOf(data, data.Length);
                        peerState.Aim = NetProtocol.AimOf(data, data.Length);
                        peerState.HasInput = true;
                        if (Status.StartsWith("host: listening")) Status = "host: client joined (id " + peerState.Id + ")";
                        continue;
                    }
                    // 客机购买请求。这里只登记，真正扣钱换枪在主线程 ApplyHostInputs -> Combat.RemoteBuy
                    if (NetProtocol.TryUnpackBuy(data, data.Length, out int buyIndex))
                    {
                        var buyer = RegisterPeer(fromPoint, false);
                        if (buyer is not null && !buyer.Watching)
                        {
                            buyer.LastSeen = Now();
                            buyer.BuyRequest = buyIndex;
                        }
                        continue;
                    }
                }
                else if (IsClient)
                {
                    // 主机分配客机 id（0 = 房间已满被拒绝）
                    if (NetProtocol.TryUnpackWelcome(data, data.Length, out int clientId))
                    {
                        if (clientId == 0)
                        {
                            rejected = true;
                            Status = "client: room full, rejected";
                            NetLog.Write("net: join rejected (room full)");
                        }
                        else if (myId != clientId)
                        {
                            myId = clientId;
                            Status = "client: connected (id " + clientId + (watching ? " spectator" : "") + ")";
                            NetLog.Write("net: assigned client id=" + clientId + (watching ? " (spectator)" : ""));
                        }
                        continue;
                    }
                    // 开始对局指令：带着本局要接管的 bot Id（0 = 观战 / 没分到机器人）
                    if (NetProtocol.TryUnpackStart(data, data.Length, out int botId))
                    {
                        assignedBot = botId;
                        started = true;
                        Status = "client: match started" + (botId > 0 ? ", controlling bot " + botId : " (spectator)");
                        NetLog.Write("net: start received bot=" + botId);
                        continue;
                    }
                    var wire = NetProtocol.UnpackSnapshot(data, data.Length);
                    if (wire is not null)
                    {
                        if (snapshotFrames == 0)
                            NetLog.Write("net: client first snapshot " + data.Length + " bytes, actor=" + wire.Actors.Length + ", scores=" + (wire.Scores?.Length ?? 0));
                        snapshotFrames++;
                        lastPacketAt = Now();
                        // 记录快照到达间隔（判断主机是否稳定 30Hz、有没有丢包造成的长间隔）
                        double arrived = lastPacketAt;
                        if (perfLastArrival > 0)
                        {
                            double gapNow = arrived - perfLastArrival;
                            perfGapSum += gapNow;
                            if (gapNow > perfGapMax) perfGapMax = gapNow;
                        }
                        perfLastArrival = arrived;
                        perfClientSnaps++;
                        latest = NetWire.ToCombat(wire, Language);
                        // 与主机侧「sys: host freeze=」对照，判断倒计时差在哪一端
                        if (wire.Freeze > 0 && Now() - lastFreezeLog >= .5)
                        {
                            lastFreezeLog = Now();
                            NetLog.Write($"sys: client freeze={wire.Freeze:0.00} round={wire.Round}");
                        }
                        // 能收到快照说明主机已经在打——就算开始指令那个包丢了也不能一直等
                        if (!started)
                        {
                            started = true;
                            NetLog.Write("net: snapshot received without start packet, treat as started");
                        }
                        if (!Status.StartsWith("client: match started"))
                            Status = "client: connected " + peer + ":" + peerPort;
                    }
                    else if (badSnapshots == 0 && data.Length > 1 && data[0] == NetProtocol.MsgSnapshot)
                    {
                        // 包到了但解不开（截断/版本不符），记一条，避免只能靠「画面不动」猜
                        badSnapshots++;
                        NetLog.Write("net: client got snapshot packet but failed to unpack size=" + data.Length);
                    }
                }
            }
            catch (SocketException) { /* 超时继续等 */ }
            catch (ObjectDisposedException) { break; }
            catch (Exception ex)
            {
                LastError = ex.GetType().Name + ": " + ex.Message;
                NetLog.Write("net: receive error " + LastError);
            }
        }
    }

    private static void Send(byte[] packet)
    {
        try { udp?.Send(packet, packet.Length); }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            NetLog.Write("net: send failed " + LastError);
        }
    }

    private static void SendTo(IPEndPoint target, byte[] packet)
    {
        try { udp?.Send(packet, packet.Length, target); }
        catch (Exception ex)
        {
            LastError = ex.GetType().Name + ": " + ex.Message;
            NetLog.Write("net: send failed " + LastError);
        }
    }

    // ── 联机流畅度取证：每秒一行，用来判断是「快照台阶」还是「重绘/模拟本身掉帧」 ──
    private static int perfClientFrames, perfClientSnaps, perfHostTicks, perfHostSnaps, perfBytesN;
    private static double perfGapSum, perfGapMax, perfLastArrival, perfWindowAt, perfBytes;
    private static bool perfHadPeer;

    /// <summary>客机：每个真正上屏的帧调用一次；每秒输出 fps / 收到的快照数 / 快照间隔 / 快照延迟。</summary>
    internal static void PerfFrame()
    {
        if (!IsClient) return;
        perfClientFrames++;
        double now = Now();
        if (perfWindowAt <= 0) { perfWindowAt = now; return; }
        double span = now - perfWindowAt;
        if (span < 1) return;
        if (started)
        {
            double gap = perfClientSnaps > 0 ? perfGapSum / perfClientSnaps * 1000 : -1;
            double age = perfLastArrival > 0 ? (now - perfLastArrival) * 1000 : -1;
            NetLog.Write($"net: client perf fps={perfClientFrames / span:0.0} snap={perfClientSnaps / span:0.0}/s gap={gap:0}ms/max{perfGapMax * 1000:0} age={age:0}ms");
        }
        perfClientFrames = 0; perfClientSnaps = 0; perfGapSum = 0; perfGapMax = 0; perfWindowAt = now;
    }

    /// <summary>主机：每次模拟步进调用一次；每秒输出模拟 tick 数 / 发出的快照数 / 包体大小。</summary>
    internal static void PerfHostTick()
    {
        if (!IsHost) return;
        perfHostTicks++;
        double now = Now();
        if (perfWindowAt <= 0) { perfWindowAt = now; return; }
        double span = now - perfWindowAt;
        if (span < 1) return;
        if (perfHadPeer)
            NetLog.Write($"net: host perf tick={perfHostTicks / span:0.0}/s snap={perfHostSnaps / span:0.0}/s size={(perfBytesN > 0 ? perfBytes / perfBytesN : 0):0}B");
        perfHostTicks = 0; perfHostSnaps = 0; perfBytes = 0; perfBytesN = 0; perfHadPeer = false; perfWindowAt = now;
    }

    private static double Now() => System.Diagnostics.Stopwatch.GetTimestamp() * (1.0 / System.Diagnostics.Stopwatch.Frequency);
}
