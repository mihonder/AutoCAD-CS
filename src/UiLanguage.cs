namespace CadDustLab;

public enum UiLanguage { Russian, English, Chinese }

internal static class GameText
{
    internal static string Pick(this UiLanguage language,string russian,string english,string? chinese=null)
        =>language==UiLanguage.Chinese?chinese??english:language==UiLanguage.English?english:russian;

    internal static string Hud(this UiLanguage language,bool captured)=>captured
        ? language.Pick("ИГРА | F6 / Esc — отпустить мышь | WASD | Shift — шаг | Ctrl — присесть | B — купить | H — сложность | G — бросить",
                        "GAME | F6 / Esc — release mouse | WASD | Shift — walk | Ctrl — crouch | B — buy | H — difficulty | G — drop",
                        "游戏 | F6 / Esc 释放鼠标 | WASD 移动 | Shift 慢走 | Ctrl 蹲下 | B 购买 | H 难度 | G 丢弃")
        : language.Pick("УПРАВЛЕНИЕ AUTOCAD | F6 — войти в игру | DUSTSTOP — закрыть игру",
                        "AUTOCAD CONTROLS | F6 — enter game | DUSTSTOP — close game",
                        "AUTOCAD 操作模式 | F6 进入游戏 | DUSTSTOP 退出游戏");

    internal static string BotName(this UiLanguage language,bool isCt,int id)
        =>$"{(isCt?"CT":"T")} — {language.Pick("Бот","Bot","机器人")} {id:00}";
}

// Store each version of transient messages so a language change also updates
// events already on screen, without resetting their lifetime or the round.
internal readonly record struct UiMessage(string Russian,string English,string? Chinese=null)
{
    internal string In(UiLanguage language)=>language.Pick(Russian,English,Chinese);
    internal static readonly UiMessage Empty=new("","");
}
