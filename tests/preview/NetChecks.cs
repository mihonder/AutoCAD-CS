using System;
using System.Linq;
using CadDustLab;
using CadDustLab.Net;

/// <summary>局域网协议与主机侧接管的离线校验（不开真实 socket）。</summary>
internal static class NetChecks
{
    internal static void Run(Scene scene)
    {
        Protocol();
        SnapshotRoundTrip(scene);
        HostAuthority(scene);
        Console.WriteLine("NETWORK CHECKS PASSED: input/join/start/buy packets, snapshot gzip round-trip and trimming, remote bind/unbind, host-side purchase, remote movement.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception("NETWORK CHECK FAILED: " + message);
    }

    private static void Protocol()
    {
        // 输入包：24 字节固定布局，阵营 / 换弹 / 开镜三个附加位都要能原样解出来
        var packet = NetProtocol.PackInput(7, 0.75, -0.5, 1.25, -0.25, true, true, false, true, 1, true, true);
        Check(packet.Length == 24, "input packet size");
        Check(NetProtocol.TryUnpackInput(packet, packet.Length, out int id, out double forward, out double strafe,
            out double yaw, out double pitch, out bool walk, out bool fire, out bool jump, out bool duck),
            "input unpack");
        Check(id == 7 && walk && fire && !jump && duck, "input flags");
        Check(Math.Abs(forward - 0.75) < 1e-4 && Math.Abs(strafe + 0.5) < 1e-4, "input axes");
        Check(Math.Abs(yaw - 1.25) < 1e-4 && Math.Abs(pitch + 0.25) < 1e-4, "input angles");
        Check(NetProtocol.TeamOf(packet, packet.Length) == 1, "input team bit");
        Check(NetProtocol.ReloadOf(packet, packet.Length), "input reload bit");
        Check(NetProtocol.AimOf(packet, packet.Length), "input aim bit");

        // 握手：观战标志 + 阵营；欢迎包回分配到的 id
        var join = NetProtocol.PackJoin(true, 0);
        Check(NetProtocol.TryUnpackJoin(join, join.Length, out bool watch, out int team) && watch && team == 0, "join packet");
        var welcome = NetProtocol.PackWelcome(3);
        Check(NetProtocol.TryUnpackWelcome(welcome, welcome.Length, out int clientId) && clientId == 3, "welcome packet");

        // 开局指令：bot id 0 表示观战
        var start = NetProtocol.PackStart(0);
        Check(NetProtocol.TryUnpackStart(start, start.Length, out int botId) && botId == 0, "start packet");

        // 购买请求：负数动作码也要能过（买弹药 -1 / -2 不能和「空值」混在一起）
        foreach (int code in new[] { 3, -1, -4 })
        {
            var buy = NetProtocol.PackBuy(code);
            Check(NetProtocol.TryUnpackBuy(buy, buy.Length, out int index) && index == code, "buy packet " + code);
        }

        Check(NetProtocol.IsBye(NetProtocol.Bye(), 2), "bye packet");
        // 坏包必须被拒绝，不能拿垃圾数据去驱动模拟
        var corrupt = new byte[24];
        Check(!NetProtocol.TryUnpackInput(corrupt, corrupt.Length, out _, out _, out _, out _, out _, out _, out _, out _, out _), "corrupt input rejected");
    }

    private static void SnapshotRoundTrip(Scene scene)
    {
        var combat = new Combat(scene);
        var big = combat.Snapshot(true) with
        {
            // 塞满弹道与特效，验证打包会按上限裁掉旧的而不是截断 JSON
            // 时间跨 2 秒，只有最近 0.25 秒的弹道应该被发出去
            Tracers = Enumerable.Range(0, 200).Select(i => new Tracer(
                new V(i, 0, 0), new V(i, 100, 0), combat.Time - (200 - i) * .01, i % 3 == 0)).ToArray(),
            Effects = Enumerable.Range(0, 200).Select(i => new Impact(new V(i, 0, 0), combat.Time, i % 2 == 0)).ToArray(),
        };
        var wire = NetWire.From(big);
        Check(wire.Actors.Length == big.Actors.Length, "snapshot actors preserved");
        // 只发 0.25 秒内的弹道
        Check(wire.Tracers.Length <= 26, "stale tracers dropped, kept " + wire.Tracers.Length);
        var packet = NetProtocol.PackSnapshot(wire);
        Check(packet.Length <= NetProtocol.MaxPacket, "snapshot packet within limit, was " + packet.Length);
        var back = NetProtocol.UnpackSnapshot(packet, packet.Length);
        Check(back is not null, "snapshot unpack");
        Check(back!.Actors.Length == big.Actors.Length, "snapshot actor count");
        Check(Math.Abs(back.Time - big.Time) < 1e-6, "snapshot time");

        // 还原成渲染快照：阵营、金额、冻结剩余秒数这些客机 HUD 依赖项都要在
        var rendered = NetWire.ToCombat(back, UiLanguage.English);
        Check(rendered.Money == big.Money && rendered.Freeze == big.Freeze, "snapshot hud fields");
        Check(rendered.PlayerTeam == big.PlayerTeam, "snapshot team");
        Check(rendered.Weapon.Id == big.Weapon.Id, "snapshot weapon");
    }

    private static void HostAuthority(Scene scene)
    {
        var combat = new Combat(scene);
        // 接管：挑一个同队存活机器人，解绑后必须真的还回 AI
        int botId = combat.BindRemote(1, 0);
        if (botId == 0) botId = combat.BindRemote(1, 1);
        Check(botId > 0, "bind remote to a bot");
        var bot = combat.RemoteBot(1);
        Check(bot is not null && bot.Id == botId && bot.RemoteClient == 1, "remote bot lookup");
        Check(combat.SnapshotFor(1).Weapon.Id == bot!.WeaponId, "snapshot for client carries its own weapon");

        // 购买：钱不够拒绝、买了不能重复买、扣钱与背包都要落到这具身体上
        bot.Money = 0;
        Check(!combat.RemoteBuy(1, 0), "buy rejected without money");
        bot.Money = 16000;
        int rifle = Array.FindIndex(Combat.Catalog, w => w.Category > 0 && w.Price <= 4000);
        Check(rifle >= 0, "catalog has an affordable weapon");
        Check(combat.RemoteBuy(1, rifle), "buy succeeds");
        Check(bot.Owned.Contains(Combat.Catalog[rifle].Id), "purchase recorded");
        Check(bot.Money < 16000, "money deducted");
        Check(!combat.RemoteBuy(1, rifle), "duplicate purchase rejected");
        Check(!combat.RemoteBuy(1, 9999), "out-of-range buy rejected");

        // 远程输入驱动身体：冻结期外必须产生位移
        if (combat.CanFight)
        {
            var before = bot.Eye;
            for (int i = 0; i < 10; i++) combat.ApplyRemote(1, 1, 0, false, 0, 0, false, false, false, 1.0 / 30);
            Check((bot.Eye - before).Length > 1, "remote input moves the body");
        }

        combat.UnbindRemote(1);
        Check(combat.RemoteBot(1) is null, "unbind releases the bot");
        Check(bot.RemoteClient == 0, "unbound bot returns to AI");

        // 未接管的客机走独立身体，不能和机器人抢位
        combat.ApplyRemote(2, 0, 0, false, 0, 0, false, false, false, 1.0 / 30);
        Check(combat.RemoteFor(2).Id == 2, "unbound client gets its own body");
    }
}
