using System;
using System.Threading;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

[assembly: CommandClass(typeof(CadDustLab.Net.NetCommands))]

namespace CadDustLab.Net;

/// <summary>
/// 局域网命令入口。游戏运行中不要执行 Modal 命令（会卡住帧定时器），
/// 先在空图纸里 CS16LAN HOST / CS16LAN JOIN，再执行 CS16 进游戏。
/// </summary>
public static class NetCommands
{
    [CommandMethod("CS16LAN", "CS16LAN", CommandFlags.Modal)]
    public static void Net()
    {
        var doc = Autodesk.AutoCAD.ApplicationServices.Core.Application.DocumentManager.MdiActiveDocument;
        if (doc is null) return;
        var ed = doc.Editor;
        var mode = ed.GetString(new PromptStringOptions("\nLAN mode [HOST/JOIN/SCAN/LEAVE/STATUS] <STATUS>: ") { AllowSpaces = false });
        if (mode.Status != PromptStatus.OK) return;
        string choice = (mode.StringResult ?? "").Trim().ToUpperInvariant();

        switch (choice)
        {
            case "HOST":
                if (NetSession.StartHost(NetSession.DefaultPort))
                {
                    NetBrowser.StartAdvertise();
                    ed.WriteMessage("\n" + NetSession.Describe() + "\nLocal IP: " + NetBrowser.LocalIp()
                        + "  (clients: CS16LAN JOIN " + NetBrowser.LocalIp() + ")\n");
                }
                else ed.WriteMessage("\nHost failed: " + NetSession.LastError + "\n");
                break;

            case "JOIN":
                string host = PickHost(ed);
                if (host.Length == 0) { ed.WriteMessage("\nCancelled.\n"); return; }
                if (NetSession.Join(host, NetSession.DefaultPort))
                    ed.WriteMessage("\n" + NetSession.Describe() + "\n");
                else
                    ed.WriteMessage("\nJoin failed: " + NetSession.LastError + "\n");
                break;

            case "SCAN":
                NetBrowser.Scan();
                // 扫描线程 1.5 秒收尾，这里等一下再打印结果（Modal 命令本身就是空闲态）
                for (int i = 0; i < 20 && NetBrowser.Busy; i++) Thread.Sleep(100);
                ed.WriteMessage("\n" + NetBrowser.State + (NetBrowser.Hosts.Count > 0 ? ": " + NetBrowser.DescribeHosts() : "") + "\n");
                break;

            case "LEAVE":
                NetSession.Leave();
                NetBrowser.StopAdvertise();
                ed.WriteMessage("\nLAN closed. Log: " + NetLog.FilePath + "\n");
                break;

            default:
                ed.WriteMessage("\n" + NetSession.Describe()
                    + "\nHost info: players=" + NetSession.HostPlayerCount + " spectator=" + NetSession.HostWatcherCount
                    + "\nLog: " + NetLog.FilePath + "\n");
                break;
        }
    }

    /// <summary>先扫描一台房间，让用户直接从列表里挑；列表为空则退回手输 IP。</summary>
    private static string PickHost(Editor ed)
    {
        if (NetBrowser.Hosts.Count == 0)
        {
            NetBrowser.Scan();
            for (int i = 0; i < 20 && NetBrowser.Busy; i++) Thread.Sleep(100);
        }
        if (NetBrowser.Hosts.Count > 0)
        {
            ed.WriteMessage("\nFound: " + NetBrowser.DescribeHosts() + "\n");
            var pick = ed.GetString(new PromptStringOptions("\nHost IP (or list number): ") { AllowSpaces = false });
            if (pick.Status != PromptStatus.OK) return "";
            string text = (pick.StringResult ?? "").Trim();
            if (int.TryParse(text, out int index) && index >= 1 && index <= NetBrowser.Hosts.Count)
                return NetBrowser.AddressOf(NetBrowser.Hosts[index - 1]);
            return text;
        }
        var ip = ed.GetString(new PromptStringOptions("\nHost IP (e.g. 192.168.1.10): ") { AllowSpaces = false });
        if (ip.Status != PromptStatus.OK) return "";
        return (ip.StringResult ?? "").Trim();
    }
}
