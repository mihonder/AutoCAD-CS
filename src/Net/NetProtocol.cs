using System;
using System.IO;
using System.Text.Json;

namespace CadDustLab.Net;

/// <summary>
/// 局域网协议：输入包走定长二进制（30 Hz，够小），快照包走 JSON（20 Hz，字段多但可读）。
/// 只依赖 BCL：BitConverter/Buffer 在 net47 到 net10 全部可用，不引第三方库。
/// </summary>
internal static class NetProtocol
{
    internal const byte Version = 1;
    internal const byte MsgInput = 3;
    internal const byte MsgSnapshot = 4;
    internal const byte MsgBye = 5;
    /// <summary>主机发令开始对局，并告知客机它接管的是哪个机器人（bot Id）。</summary>
    internal const byte MsgStart = 6;
    /// <summary>客机握手（是否观战）+ 主机分配客机 id。</summary>
    internal const byte MsgJoin = 7;
    internal const byte MsgWelcome = 8;
    /// <summary>客机购买请求（包体 4 字节 = Combat.Catalog 下标，主机侧必须再校验一次范围）。</summary>
    internal const byte MsgBuy = 9;

    /// <summary>
    /// UDP 单包安全长度。快照先 GZip 压缩再发，正常只有几百字节；
    /// 极端情况下（特效特别多）允许到 4000，走 IP 分片也能到。
    /// </summary>
    internal const int MaxPacket = 4000;

    private const int InputSize = 24;

    // ── 输入包 ──
    // 0 类型 | 1 版本 | 2-5 客户端 id | 6 标志位 | 7-10 forward | 11-14 strafe | 15-18 yaw | 19-22 pitch | 23 阵营
    // 阵营：0 = CT，1 = T，255 = 未选择（客机还没在阵营面板里确认）
    internal static byte[] PackInput(int id, double forward, double strafe, double yaw, double pitch,
        bool walk, bool fire, bool jump, bool duck, int team = 255, bool reload = false, bool aim = false)
    {
        var b = new byte[InputSize];
        b[0] = MsgInput;
        b[1] = Version;
        PutInt(b, 2, id);
        byte flags = 0;
        if (walk) flags |= 1;
        if (fire) flags |= 2;
        if (jump) flags |= 4;
        if (duck) flags |= 8;
        // 换弹意图只能随输入包上行，主机侧收到后驱动接管身体的换弹
        if (reload) flags |= 16;
        // 开镜（右键）同样是纯意图，bit 32；老主机忽略该位，不影响兼容
        if (aim) flags |= 32;
        b[6] = flags;
        // 输入包是 4 字节步长布局（7/11/15/19），必须写 float。
        // 写 8 字节 double 会让 pitch 越界到 27 > 24，Buffer.BlockCopy 直接抛异常。
        PutFloat(b, 7, forward);
        PutFloat(b, 11, strafe);
        PutFloat(b, 15, yaw);
        PutFloat(b, 19, pitch);
        b[23] = (byte)team;   // 阵营（0=CT 1=T 255=未选）；InputSize 已同步为 24
        return b;
    }

    /// <summary>读输入包里的阵营字节（不改 TryUnpackInput 的签名，避免影响既有调用点）。</summary>
    internal static int TeamOf(byte[] b, int length) => length >= 24 && b[0] == MsgInput ? b[23] : 255;

    /// <summary>读输入包里的换弹标志（bit 16），同样不动 TryUnpackInput 的签名。</summary>
    internal static bool ReloadOf(byte[] b, int length) => length >= 24 && b[0] == MsgInput && (b[6] & 16) != 0;

    /// <summary>读输入包里的开镜标志（bit 32）。</summary>
    internal static bool AimOf(byte[] b, int length) => length >= 24 && b[0] == MsgInput && (b[6] & 32) != 0;

    internal static bool TryUnpackInput(byte[] b, int length, out int id, out double forward, out double strafe,
        out double yaw, out double pitch, out bool walk, out bool fire, out bool jump, out bool duck)
    {
        id = 0; forward = strafe = yaw = pitch = 0; walk = fire = jump = duck = false;
        if (length < InputSize || b[0] != MsgInput || b[1] != Version) return false;
        id = GetInt(b, 2);
        byte flags = b[6];
        walk = (flags & 1) != 0;
        fire = (flags & 2) != 0;
        jump = (flags & 4) != 0;
        duck = (flags & 8) != 0;
        forward = GetFloat(b, 7);
        strafe = GetFloat(b, 11);
        yaw = GetFloat(b, 15);
        pitch = GetFloat(b, 19);
        return true;
    }

    // ── 快照包 ──
    /// <summary>
    /// 快照打包：JSON 先 GZip 再发。
    /// 不能把 JSON 截断到 1400 字节：截断后客户端解析失败、一帧都收不到
    /// （现象是主机在跑、客机时间不走、人机静止）。压缩后正常只有几百字节。
    /// 首字节 0x1F 0x8B = 压缩包；以 '{' 开头 = 明文，接收端两种都认。
    /// </summary>
    internal static byte[] PackSnapshot(WireSnapshot snapshot)
    {
        // 超过上限时逐级丢掉最旧的特效与弹道再重打包，保证每一帧都是合法 JSON
        byte[] payload = CompressSnapshot(snapshot);
        for (int i = 0; i < 5 && payload.Length + 2 > MaxPacket; i++)
        {
            snapshot.Effects = TrimOldest(snapshot.Effects, snapshot.Effects.Length * 3 / 4);
            snapshot.Tracers = TrimOldest(snapshot.Tracers, snapshot.Tracers.Length * 3 / 4);
            payload = CompressSnapshot(snapshot);
        }
        var b = new byte[payload.Length + 2];
        b[0] = MsgSnapshot;
        b[1] = Version;
        Buffer.BlockCopy(payload, 0, b, 2, payload.Length);
        return b;
    }

    /// <summary>JSON → GZip；压不动就退回原文（原文更小或压缩异常时）。</summary>
    private static byte[] CompressSnapshot(WireSnapshot snapshot)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(snapshot);
        using var ms = new MemoryStream(json.Length / 4 + 64);
        using (var zip = new System.IO.Compression.GZipStream(ms, System.IO.Compression.CompressionLevel.Fastest, true))
            zip.Write(json, 0, json.Length);
        var packed = ms.ToArray();
        return packed.Length < json.Length ? packed : json;
    }

    /// <summary>保留数组尾部（最新）的 keep 项；keep 小于 0 按 0 处理。</summary>
    private static T[] TrimOldest<T>(T[] list, int keep)
    {
        if (list is null) return Array.Empty<T>();
        if (keep < 0) keep = 0;
        if (list.Length <= keep) return list;
        var result = new T[keep];
        Array.Copy(list, list.Length - keep, result, 0, keep);
        return result;
    }

    internal static WireSnapshot? UnpackSnapshot(byte[] b, int length)
    {
        if (length < 3 || b[0] != MsgSnapshot || b[1] != Version) return null;
        try
        {
            ReadOnlySpan<byte> body = new(b, 2, length - 2);
            if (body.Length > 1 && body[0] == 0x1F && body[1] == 0x8B)
            {
                using var input = new MemoryStream(body.ToArray());
                using var zip = new System.IO.Compression.GZipStream(input, System.IO.Compression.CompressionMode.Decompress);
                using var output = new MemoryStream();
                zip.CopyTo(output);
                return JsonSerializer.Deserialize<WireSnapshot>(output.ToArray());
            }
            return JsonSerializer.Deserialize<WireSnapshot>(body);
        }
        catch { return null; }
    }

    internal static byte[] Bye()
    {
        var b = new byte[2];
        b[0] = MsgBye;
        b[1] = Version;
        return b;
    }

    /// <summary>开始对局指令：2 类型/版本 + 4 字节 bot Id。</summary>
    internal static byte[] PackStart(int botId)
    {
        var b = new byte[6];
        b[0] = MsgStart;
        b[1] = Version;
        PutInt(b, 2, botId);
        return b;
    }

    internal static bool TryUnpackStart(byte[] b, int length, out int botId)
    {
        botId = 0;
        if (length < 6 || b[0] != MsgStart || b[1] != Version) return false;
        botId = GetInt(b, 2);
        return true;
    }

    internal static bool IsBye(byte[] b, int length) => length >= 1 && b[0] == MsgBye;

    // ── 握手包 ──
    // 客机 → 主机：4 字节，第 3 字节 bit0 = 观战，第 4 字节 = 阵营（0=CT 1=T 255=未选）。
    // 也算保活包（大厅等待期间每 0.5 秒一次），所以阵营能在开局前就同步给主机。
    internal static byte[] PackJoin(bool watch, int team = 255)
    {
        var b = new byte[4];
        b[0] = MsgJoin;
        b[1] = Version;
        b[2] = (byte)(watch ? 1 : 0);
        b[3] = (byte)team;
        return b;
    }

    internal static bool TryUnpackJoin(byte[] b, int length, out bool watch, out int team)
    {
        watch = false;
        team = 255;
        if (length < 3 || b[0] != MsgJoin || b[1] != Version) return false;
        watch = (b[2] & 1) != 0;
        if (length >= 4) team = b[3];
        return true;
    }

    // 主机 → 客机：6 字节，4 字节客机 id。0 表示房间已满、拒绝加入。
    internal static byte[] PackWelcome(int clientId)
    {
        var b = new byte[6];
        b[0] = MsgWelcome;
        b[1] = Version;
        PutInt(b, 2, clientId);
        return b;
    }

    internal static bool TryUnpackWelcome(byte[] b, int length, out int clientId)
    {
        clientId = 0;
        if (length < 6 || b[0] != MsgWelcome || b[1] != Version) return false;
        clientId = GetInt(b, 2);
        return true;
    }

    // ── 购买请求 ──
    // 客机 → 主机：6 字节 = 类型/版本 + 4 字节 Catalog 下标。
    // 主机侧收到后必须用 Combat.RemoteBuy 里的范围校验再判一次，坏包不能直接拿去索引
    internal static byte[] PackBuy(int index)
    {
        var b = new byte[6];
        b[0] = MsgBuy;
        b[1] = Version;
        PutInt(b, 2, index);
        return b;
    }

    internal static bool TryUnpackBuy(byte[] b, int length, out int index)
    {
        index = -1;
        if (length < 6 || b[0] != MsgBuy || b[1] != Version) return false;
        index = GetInt(b, 2);
        return true;
    }

    private static void PutInt(byte[] b, int offset, int value)
    {
        var t = BitConverter.GetBytes(value);
        Buffer.BlockCopy(t, 0, b, offset, 4);
    }

    private static int GetInt(byte[] b, int offset) => BitConverter.ToInt32(b, offset);

    private static void PutFloat(byte[] b, int offset, double value) =>
        Buffer.BlockCopy(BitConverter.GetBytes((float)value), 0, b, offset, 4);

    private static double GetFloat(byte[] b, int offset) => BitConverter.ToSingle(b, offset);
}
