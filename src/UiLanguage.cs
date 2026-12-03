namespace CadDustLab;

public enum UiLanguage { Russian, English, Chinese }

internal static class GameText
{
    internal static string Pick(this UiLanguage language,string russian,string english,string? chinese=null)
        =>language switch
        {
            UiLanguage.English=>english,
            UiLanguage.Chinese=>chinese ?? Zh(english),
            _=>russian
        };

    // Chinese localization table keyed by the English source string, so legacy
    // call sites that only pass two variants still render Chinese correctly.
    private static readonly Dictionary<string,string> ZhMap=new(StringComparer.Ordinal)
    {
        ["Bot"]="机器人",
        ["You"]="你",
        ["Player"]="玩家",
        ["Health"]="生命",
        ["Armor"]="护甲",
        ["Money"]="金钱",
        ["Kills"]="击杀",
        ["Deaths"]="死亡",
        ["Alive"]="存活",
        ["Dead"]="阵亡",
        ["Status"]="状态",
        ["Ammo"]="弹药",
        ["Knife"]="匕首",
        ["Reloading..."]="换弹中...",
        ["Owned"]="已有",
        ["  [SELECTED]"]="  [已选]",
        ["BUY WEAPONS"]="购买武器",
        ["PISTOLS"]="手枪",
        ["SHOTGUNS"]="霰弹枪",
        ["SUBMACHINE GUNS"]="冲锋枪",
        ["RIFLES"]="步枪",
        ["MACHINE GUN"]="机枪",
        ["B — BUY"]="B — 购买",
        ["B — buy. Money and ammo are limited."]="B — 购买。金钱和弹药是有限的。",
        ["LANGUAGE"]="语言选择",
        ["ROUND"]="回合",
        ["ROUND WARMUP"]="回合准备",
        ["SECONDS TO START"]="秒后开始",
        ["Next round in 5 seconds"]="5 秒后进入下一回合",
        ["YOU DIED"]="你已阵亡",
        ["Respawning in 3 seconds"]="3 秒后复活",
        ["CHASE CAM"]="跟随视角",
        ["FREE CAMERA"]="自由视角",
        ["MAP"]="地图",
        ["DUST 2 MAP | SPECTATING"]="DUST 2 地图 | 观战",
        ["No players alive"]="没有存活的玩家",
        ["DUST 2 — SCOREBOARD"]="DUST 2 — 计分板",
        ["Hold Tab to view the scoreboard"]="按住 Tab 查看计分板",
        ["CHOOSE TEAM"]="选择队伍",
        ["1  TERRORISTS — T"]="1  恐怖分子 — T",
        ["2  COUNTER-TERRORISTS — CT"]="2  反恐精英 — CT",
        ["TERRORISTS — T"]="恐怖分子 — T",
        ["COUNTER-TERRORISTS — CT"]="反恐精英 — CT",
        ["Switching teams starts a new round. Bots balance the teams to 5 vs 5."]="换队将开始新回合，机器人会自动平衡为 5 对 5。",
        ["BOT DIFFICULTY"]="机器人难度",
        ["Changes reaction time, accuracy, bursts and pursuit"]="改变反应速度、精度、连发与追击",
        ["PAUSED — AUTOCAD CONTROLS"]="已暂停 — AutoCAD 操作",
        ["F6 — ENTER GAME"]="F6 — 进入游戏",
        ["0 / B / Esc  Close"]="0 / B / Esc  关闭",
        ["0  Back     B / Esc  Close"]="0  返回    B / Esc  关闭",
        ["0 / L / Esc — close"]="0 / L / Esc — 关闭",
        ["H / Esc — close. F6 — release controls"]="H / Esc — 关闭。F6 — 释放控制",
        ["M / Esc — close. F6 — release controls"]="M / Esc — 关闭。F6 — 释放控制",
        ["Space — camera | LMB / RMB — switch bot | Hold Space for 1.2 s to restart"]="Space — 切换视角 | 左键 / 右键 — 切换观察机器人 | 按住 Space 1.2 秒重开回合",
        ["Not enough money"]="金钱不足",
        ["Buy a weapon first"]="请先购买武器",
        ["Ammo reserve is full"]="备用弹药已满",
        ["Armor is already full"]="护甲已满",
        ["Bought Kevlar for $650"]="已购买防弹衣 650 美元",
        ["Invalid choice. 0 — back, B — close"]="无效选项。0 — 返回，B — 关闭",
        ["You already own this weapon"]="你已经拥有该武器",
        ["No spare ammo. B–6 / B–7 — buy"]="没有备用弹药。B–6 / B–7 购买",
        ["You respawned. B — buy"]="你已复活。B — 购买",
        ["Easy"]="简单",
        ["Normal"]="普通",
        ["Hard"]="困难",
        ["Expert"]="专家",
        ["Press L to change language"]="按 L 切换语言"
    };

    internal static string Zh(string english)=>ZhMap.TryGetValue(english,out var zh)?zh:english;

    internal static string Hud(this UiLanguage language,bool captured)=>captured
        ? language.Pick("ИГРА | F6 / Esc — отпустить мышь | WASD | Shift — шаг | Ctrl — присесть | B — купить | H — сложность | G — бросить",
                        "GAME | F6 / Esc — release mouse | WASD | Shift — walk | Ctrl — crouch | B — buy | H — difficulty | G — drop",
                        "游戏 | F6 / Esc — 释放鼠标 | WASD — 移动 | Shift — 慢走 | Ctrl — 蹲下 | B — 购买 | H — 难度 | G — 丢弃")
        : language.Pick("УПРАВЛЕНИЕ AUTOCAD | F6 — войти в игру | DUSTSTOP — закрыть игру",
                        "AUTOCAD CONTROLS | F6 — enter game | DUSTSTOP — close game",
                        "AutoCAD 操作 | F6 — 进入游戏 | DUSTSTOP — 关闭游戏");

    internal static string BotName(this UiLanguage language,bool isCt,int id)
        =>$"{(isCt?"CT":"T")} — {language.Pick("Бот","Bot","机器人")} {id:00}";
}

// Store every language variant of transient messages so a language change also
// updates events already on screen, without resetting their lifetime or round.
internal readonly record struct UiMessage(string Russian,string English,string? Chinese=null)
{
    internal string In(UiLanguage language)=>language.Pick(Russian,English,Chinese);
    internal static readonly UiMessage Empty=new("","");
}
