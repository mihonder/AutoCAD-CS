using System;
using System.IO;

namespace CadDustLab.Net;

/// <summary>
/// 局域网诊断日志：写入临时目录下的 log 文件。
/// 网络线程与渲染线程都会调用，内部串行化；任何 IO 异常都吞掉，不影响对局。
/// </summary>
internal static class NetLog
{
    private static readonly object sync = new();
    private static readonly string file = Path.Combine(Path.GetTempPath(), "AutoCADCS-lan.log");

    /// <summary>日志文件完整路径，出问题时按它去翻。</summary>
    internal static string FilePath => file;

    internal static void Write(string message)
    {
        lock (sync)
        {
            try
            {
                // 超过 4 MB 直接重开，避免长时间联机把盘写满
                var info = new FileInfo(file);
                if (info.Exists && info.Length > 4 * 1024 * 1024) File.Delete(file);
                File.AppendAllText(file, DateTime.Now.ToString("HH:mm:ss.fff ") + message + Environment.NewLine);
            }
            catch { /* 日志写不进去不影响对局 */ }
        }
    }
}
