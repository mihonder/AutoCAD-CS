using System;
using System.Linq;

namespace CadDustLab.Net;

/// <summary>
/// 线路上的快照结构。刻意不直接序列化 <see cref="CombatSnapshot"/>：
/// 它含 WeaponSpec / UiMessage 等游戏内部类型，跨版本字段一变就断，这里只搬运渲染必需的字段。
/// 字段都是可选的：反序列化时缺少的成员留默认值，因此新旧客户端可以互通。
/// </summary>
internal sealed class WireSnapshot
{
    public double Time { get; set; }
    public WireActor[] Actors { get; set; } = Array.Empty<WireActor>();
    /// <summary>比分表（含每具身体的存活状态）。客机「我方 / 对方剩余人数」与记分板都按它统计。</summary>
    public WireScore[] Scores { get; set; } = Array.Empty<WireScore>();
    public string WeaponId { get; set; } = "glock";
    public int Ammo { get; set; }
    public int Reserve { get; set; }
    public int Money { get; set; }
    public int Health { get; set; }
    public int Armor { get; set; }
    public int Kills { get; set; }
    public int Menu { get; set; }
    public bool Dead { get; set; }
    public bool Scoped { get; set; }
    /// <summary>命中 / 击杀红叉动画。客机不跑模拟，不带过来就永远没有击杀动画。</summary>
    public bool HitMarker { get; set; }
    public bool Flash { get; set; }
    public double Recoil { get; set; }
    public double Reload { get; set; }
    public double Spread { get; set; }
    public int ZoomLevel { get; set; }
    public double Fov { get; set; } = 90;
    public string Notice { get; set; } = "";
    public string[] Feed { get; set; } = Array.Empty<string>();
    public bool Score { get; set; }
    public bool Rounds { get; set; }
    public int Round { get; set; }
    public double Remaining { get; set; }
    /// <summary>开局冻结剩余秒数。客机不跑本地模拟，不带过来就没有准备面板和倒计时数字。</summary>
    public double Freeze { get; set; }
    public int TWins { get; set; }
    public int CtWins { get; set; }
    public string RoundResult { get; set; } = "";
    public double WalkPhase { get; set; }
    public double MoveSpeed { get; set; }
    public string[] Owned { get; set; } = Array.Empty<string>();
    public int Difficulty { get; set; }
    public bool Paused { get; set; }
    /// <summary>弹道曳光（0.25 秒内）。客机没有本地模拟，不带过来就看不到任何枪的弹道。</summary>
    public WireTracer[] Tracers { get; set; } = Array.Empty<WireTracer>();
    /// <summary>命中特效（火花 / 血雾）。客机不跑模拟，不带过来就永远没有命中火花。</summary>
    public WireImpact[] Effects { get; set; } = Array.Empty<WireImpact>();
}

/// <summary>一个命中特效点：位置 + 发生时刻 + 是否血雾。</summary>
internal sealed class WireImpact
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double Time { get; set; }
    public bool Blood { get; set; }
}

/// <summary>一条弹道的两个端点与开火时刻。</summary>
internal sealed class WireTracer
{
    public double FromX { get; set; }
    public double FromY { get; set; }
    public double FromZ { get; set; }
    public double ToX { get; set; }
    public double ToY { get; set; }
    public double ToZ { get; set; }
    public double Time { get; set; }
    public bool Bright { get; set; }
}

/// <summary>比分表一行：名字 / 阵营 / 击杀 / 死亡 / 是否阵亡。</summary>
internal sealed class WireScore
{
    public string Name { get; set; } = "";
    public bool IsCt { get; set; }
    public int Kills { get; set; }
    public int Deaths { get; set; }
    public bool Dead { get; set; }
}

internal sealed class WireActor
{
    public int Id { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public bool IsCt { get; set; }
    public double WalkPhase { get; set; }
    public double Heading { get; set; }
    public double Speed { get; set; }
    public double Fall { get; set; }
    public bool Hit { get; set; }
    /// <summary>手上模型编码（0 步枪类 1 手枪 2 刀），见 Combat.GunCode。</summary>
    public int Gun { get; set; }
    /// <summary>下蹲融合值 0~1。客机没有本地模拟，不带过来就永远按站姿算，蹲着的角色脚部会埋地。</summary>
    public double Crouch { get; set; }
    /// <summary>这具身体的换弹进度 0~1（0 = 没在换弹）。客机换弹动画靠它。</summary>
    public double Rel { get; set; }
    /// <summary>击杀方阵营（-1 未知 / 0 T / 1 CT）。客机小地图红叉要按自己阵营判断，不带就永远没叉。</summary>
    public int KillerCt { get; set; } = -1;
}

internal static class NetWire
{
    internal static WireSnapshot From(CombatSnapshot s)
    {
        var actors = s.Actors is null ? Array.Empty<WireActor>() : s.Actors.Select(a => new WireActor
        {
            Id = a.Id,
            X = a.Eye.X, Y = a.Eye.Y, Z = a.Eye.Z,
            IsCt = a.IsCt,
            WalkPhase = a.WalkPhase,
            Heading = a.Heading,
            Speed = a.Speed,
            Fall = a.Fall,
            Hit = a.Hit,
            Gun = a.Gun,
            Crouch = a.Crouch,
            Rel = a.Reload,
            KillerCt = a.KillerCt,
        }).ToArray();
        return new WireSnapshot
        {
            Time = s.Time,
            Actors = actors,
            Scores = (s.Scores ?? Array.Empty<ScoreRow>()).Select(r => new WireScore
            {
                Name = r.Name, IsCt = r.IsCt, Kills = r.Kills, Deaths = r.Deaths, Dead = r.Dead
            }).ToArray(),
            WeaponId = s.Weapon?.Id ?? "glock",
            Ammo = s.Ammo,
            Reserve = s.Reserve,
            Money = s.Money,
            Health = s.Health,
            Armor = s.Armor,
            Kills = s.Kills,
            Menu = s.Menu,
            Dead = s.Dead,
            Scoped = s.Scoped,
            HitMarker = s.HitMarker,
            Flash = s.Flash,
            Recoil = s.Recoil,
            Reload = s.Reload,
            Spread = s.Spread,
            ZoomLevel = s.ZoomLevel,
            Fov = s.Fov,
            Notice = s.Notice ?? "",
            Feed = s.Feed ?? Array.Empty<string>(),
            Score = s.Score,
            Rounds = s.Rounds,
            Round = s.Round,
            Remaining = s.Remaining,
            Freeze = s.Freeze,
            TWins = s.TWins,
            CtWins = s.CtWins,
            RoundResult = s.RoundResult ?? "",
            WalkPhase = s.WalkPhase,
            MoveSpeed = s.MoveSpeed,
            Owned = s.Owned ?? Array.Empty<string>(),
            Difficulty = s.Difficulty,
            Paused = s.Paused,
            // 只发仍然有效的弹道（0.25 秒内），否则陈旧弹道会把每帧包体撑大
            Tracers = (s.Tracers ?? Array.Empty<Tracer>()).Where(t => s.Time - t.Time <= .25)
                .Select(t => new WireTracer
            {
                FromX = t.From.X, FromY = t.From.Y, FromZ = t.From.Z,
                ToX = t.To.X, ToY = t.To.Y, ToZ = t.To.Z,
                Time = t.Time, Bright = t.Bright,
            }).ToArray(),
            // 命中火花 / 血雾只带最近 24 个（主机最多 48 个，全带会顶到包体上限）
            Effects = (s.Effects ?? Array.Empty<Impact>()).Skip(Math.Max(0, (s.Effects?.Length ?? 0) - 24))
                .Select(e => new WireImpact
            {
                X = e.Position.X, Y = e.Position.Y, Z = e.Position.Z, Time = e.Time, Blood = e.Blood,
            }).ToArray(),
        };
    }

    /// <summary>客机侧：把网络快照还原成渲染用的 CombatSnapshot（本地不跑模拟）。</summary>
    internal static CombatSnapshot ToCombat(WireSnapshot w, UiLanguage language)
    {
        var actors = w.Actors.Select(a => new ActorView(a.Id, new V(a.X, a.Y, a.Z), a.IsCt, a.WalkPhase, a.Fall, a.Hit)
        {
            Heading = a.Heading,
            Speed = a.Speed,
            Gun = a.Gun,
            Crouch = a.Crouch,
            Reload = a.Rel,
            // 击杀方阵营也随快照过来，客机的小地图红叉按自己阵营判断
            KillerCt = a.KillerCt,
        }).ToArray();
        var weapon = Combat.Catalog.FirstOrDefault(x => x.Id == w.WeaponId) ?? Combat.Catalog[0];
        // 快照不带 PlayerEye / PlayerHeading，直接取等于 (0,0,0) / 0，
        // 小地图上的「自己」箭头就固定画在世界原点，敌我遮挡判定也从原点发出。
        // 这里按主机分配的本机机器人 id 从 actors 里取真实位置与朝向。
        ActorView? self = null;
        int myBot = NetSession.AssignedBot;
        if (myBot > 0)
            foreach (var a in actors)
                if (a.Id == myBot) { self = a; break; }
        return new CombatSnapshot(
            w.Time, actors, Array.Empty<Impact>(), weapon,
            w.Ammo,
            // 换弹动画：快照顶层的 Reload 是主机玩家的，客机接管机器人换弹时要用自己那具身体的进度
            self?.Reload ?? w.Reload,
            w.Recoil, w.Flash, w.HitMarker,
            w.Health, w.Armor, w.Kills, w.Menu, w.Dead, w.Scoped,
            w.Notice, w.Feed)
        {
            PlayerEye = self?.Eye ?? default,
            PlayerHeading = self?.Heading ?? 0,
            // 比分表原样带过来，客机的「我方 / 对方剩余人数」按它统计（不带就永远是 0 VS 0）
            Scores = (w.Scores ?? Array.Empty<WireScore>())
                .Select(r => new ScoreRow(
                    self is { } me && r.Name == $"{(me.IsCt?"CT":"T")} {me.Id:00}" ? language.Pick("Вы","You","你") : r.Name,
                    r.IsCt, r.Kills, r.Deaths, r.Dead)).ToArray(),
            Language = language,
            Money = w.Money,
            Reserve = w.Reserve,
            Score = w.Score,
            Owned = w.Owned,
            WalkPhase = w.WalkPhase,
            MoveSpeed = w.MoveSpeed,
            Difficulty = w.Difficulty,
            ZoomLevel = w.ZoomLevel,
            Fov = w.Fov,
            Spread = w.Spread,
            Rounds = w.Rounds,
            Paused = w.Paused,
            Round = w.Round,
            Remaining = w.Remaining,
            // 客机的开局准备面板 / 倒计时数字完全依赖这一项
            Freeze = w.Freeze,
            RoundResult = w.RoundResult,
            TWins = w.TWins,
            CtWins = w.CtWins,
            // 客机自己的阵营以主机实际分配给自己的那具身体为准（本机选的阵营可能和分配结果不一致，
            // 用选的值会出现「队友显示敌人颜色、敌人显示队友颜色」）。没分到身体时退回本机选择的阵营。
            PlayerTeam = self is { } mine
                ? (mine.IsCt ? Team.CT : Team.T)
                : (NetSession.LocalTeamPick == 0 ? Team.CT : Team.T),
            // 弹道曳光（客机本地不模拟，必须由主机带过来）
            Tracers = (w.Tracers ?? Array.Empty<WireTracer>()).Select(t => new Tracer(
                new V(t.FromX, t.FromY, t.FromZ),
                new V(t.ToX, t.ToY, t.ToZ),
                t.Time, t.Bright)).ToArray(),
            // 命中火花 / 血雾（客机本地不模拟，只能靠主机下发）
            Effects = (w.Effects ?? Array.Empty<WireImpact>()).Select(e => new Impact(
                new V(e.X, e.Y, e.Z), e.Time, e.Blood)).ToArray(),
        };
    }
}
