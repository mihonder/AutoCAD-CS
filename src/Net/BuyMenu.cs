namespace CadDustLab.Net;

/// <summary>
/// 客机的购买菜单状态机（只做导航，不画界面）。
/// 客机把当前页写进渲染快照的 Menu，界面完全由上游 GameDrawing 的购买菜单绘制，
/// 所以客机看到的样式 / 排版 / 价格与主机一致。
/// 动作码：&gt;= 0 = Catalog 下标买枪；-1 主武器弹药；-2 手枪弹药；-3 防弹衣；-4 再次购买上次的枪。
/// 动作码由 NetSession.RequestBuy 上行，主机 Combat.RemoteBuy 再校验一次。
/// </summary>
internal static class BuyMenu
{
    /// <summary>-1 = 关闭；0 = 主菜单；1..5 = 分类页（与 Combat.Menu 取值一致）。</summary>
    internal static int Page = -1;
    internal static bool Open => Page >= 0;

    internal static void Toggle() => Page = Page >= 0 ? -1 : 0;

    internal static void Close() => Page = -1;

    /// <summary>处理一个数字键（0..9）。返回动作码；-99 表示只有页面切换、没有购买动作。</summary>
    internal static int Digit(int digit)
    {
        if (Page < 0) return -99;
        if (digit == 0)
        {
            // 主菜单里按 0 = 关闭；分类页里按 0 = 回主菜单（与主机一致）
            Page = Page == 0 ? -1 : 0;
            return -99;
        }
        if (Page == 0)
        {
            if (digit <= 5) { Page = digit; return -99; }
            if (digit == 6) return -1;
            if (digit == 7) return -2;
            if (digit == 8) return -3;
            if (digit == 9) return -4;
            return -99;
        }
        var catalog = Combat.Catalog;
        for (int i = 0; i < catalog.Length; i++)
            if (catalog[i].Category == Page && catalog[i].MenuSlot == digit)
            {
                Page = 0;   // 买完退回主菜单，和主机 Buy 的行为一致
                return i;
            }
        return -99;
    }
}
