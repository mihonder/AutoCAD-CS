using System.Text.Json;
using CadDustLab;

static class LanguageChecks
{
    static void Check(bool ok,string message){if(!ok)throw new Exception(message);}

    internal static void Run(string? exportPath)
    {
        var scene=new Scene(File.ReadAllText("../../assets/scene.json"),true);
        var player=new Player(scene);
        var game=new Combat(scene,true);
        game.RestartRound(player);
        var input=new PhysicalInput();
        var keys=new bool[256];
        double now=100;
        void Press(params int[] sequence)
        {
            foreach(int key in sequence)
            {
                keys[key]=true;input.Sample(keys,now+=2);
                keys[key]=false;input.Sample(keys,now+=2);
            }
            game.Step(.001,player,new(Actions:input.Read(now).Actions));
        }
        const int L=KeyActions.LanguageKey;
        // The Chinese fork starts in Chinese; keypad 1/2/3 map to Russian/English/Chinese.
        // The menu opens on L and the digit is consumed on the following sample.
        Check(game.Language==UiLanguage.Chinese,"Fork should start in Chinese");
        void SetLanguage(int digit){Press(L);Press(digit);}
        input.Capture(true);
        SetLanguage(0x61);
        Check(game.Language==UiLanguage.Russian&&!game.MenuOpen,"Paused input switched language");
        var samples=new List<object>();
        void Inspect(string name,CombatSnapshot snapshot,params string[] expected)
        {
            var frame=scene.Render(game.Time,game.RenderCamera(player),snapshot);
            var batch=VectorBatch.Build(frame);
            var strings=batch.Labels.Select(l=>l.Text).ToArray();
            Check(expected.All(strings.Contains),"Missing label in "+name+": "+string.Join(" / ",expected));
            string hint=snapshot.Paused
                ? snapshot.Language.Pick("F6, затем L — язык","F6, then L for language","按 F6 进入游戏，按 L 切换语言")
                : snapshot.Language.Pick("Нажмите L, чтобы сменить язык","Press L to change language","按 L 切换语言");
            Check(strings.Contains(hint),"Missing language hint in "+snapshot.Language+": "+string.Join(" / ",strings));
            if(snapshot.Language!=UiLanguage.Russian)
                Check(!strings.Any(s=>s.Any(c=>c>='А'&&c<='я'||c=='Ё'||c=='ё')),"Cyrillic in "+snapshot.Language+" "+name);
            if(exportPath!=null)samples.Add(new{name,language=snapshot.Language.ToString(),hud=snapshot.Language.Hud(!snapshot.Paused),batch.Labels,batch.Strokes});
        }

        var before=game.Snapshot();
        var locales=new[]{
            (UiLanguage.Russian,0x61),
            (UiLanguage.English,0x62),
            (UiLanguage.Chinese,0x63)
        };
        foreach(var (lang,keypad) in locales)
        {
            if(lang!=game.Language){SetLanguage((int)keypad);}
            Check(game.Language==lang&&!game.MenuOpen&&game.RoundNumber==before.Round&&game.Money==before.Money&&game.Weapon==before.Weapon,"Selection changed game state");
            string Pick(string ru,string en,string zh)=>lang.Pick(ru,en,zh);
            var live=game.Snapshot() with{Freeze=0};
            Inspect("hud",live,Pick("Здоровье: 100","Health: 100","生命: 100"));
            Inspect("reload",live with{Reload=.5},Pick("Перезарядка...","Reloading...","换弹中..."));
            Inspect("result",live with{RoundResult=Pick("ПОБЕДА CT","COUNTER-TERRORISTS WIN","反恐精英获胜"),Feed=new[]{lang.Pick("Вы","You","你")+"  >  CT 01  [DESERT EAGLE]"}},Pick("Следующий раунд через 5 секунд","Next round in 5 seconds","5 秒后进入下一回合"));
            Inspect("paused",live with{Paused=true},Pick("F6 — ВОЙТИ В ИГРУ","F6 — ENTER GAME","F6 — 进入游戏"));
            Inspect("freeze",game.Snapshot(),Pick("ПОДГОТОВКА РАУНДА","ROUND WARMUP","回合准备"));
            Inspect("score",live with{Score=true},lang.Pick("Вы","You","你"),Pick("DUST 2 — ТАБЛИЦА СЧЁТА","DUST 2 — SCOREBOARD","DUST 2 — 计分板"));
            Inspect("score-freeze",game.Snapshot() with{Score=true},Pick("Игрок","Player","玩家"));
            Press(0x42);
            Inspect("buy",game.Snapshot(),Pick("8  Бронежилет","8  Kevlar vest","8  防弹衣"));
            for(int category=1;category<=5;category++)
            {
                Press(0x30+category);
                Inspect("buy-"+category,game.Snapshot(),"1  "+Combat.Catalog.First(w=>w.Category==category).Name);
                Press(0x30);
            }
            Press(27,0x48);
            Inspect("difficulty",game.Snapshot(),Pick("4  Эксперт","4  Expert","4  专家"));
            Press(27,0x4d);
            Inspect("team",game.Snapshot(),Pick("ВЫБОР КОМАНДЫ","CHOOSE TEAM","选择队伍"));
            Press(L,0x35,0x42,0x4d);
            Check(game.Menu==Combat.LanguageMenu,"Language menu leaked unrelated actions");
            Inspect("language",game.Snapshot(),lang switch{
                UiLanguage.Russian=>"1  Русский  [ВЫБРАНО]",
                UiLanguage.English=>"2  English  [SELECTED]",
                _=>"3  中文（简体）  [已选]"});
            foreach(int cancel in new[]{0x30,L,27}){Press(cancel);Check(!game.MenuOpen&&game.Language==lang,"Cancel changed language");Press(L);}
            Press(27);
            var dead=live with{Dead=true,SpectatorName=lang.BotName(true,5),Notice="",DeathRemaining=1.2};
            Inspect("death",dead with{DeathCamera=true},Pick("ВЫ УБИТЫ","YOU DIED","你已阵亡"));
            Inspect("chase",dead);
            Inspect("free",dead with{SpectatorMode=1});
            Inspect("plan",dead with{SpectatorMode=2},Pick("МИД","MID","中路"),Pick("ТН — ТОННЕЛИ","TN — TUNNELS","TN — 隧道"));
            Inspect("plan-menu",dead with{SpectatorMode=2,Menu=Combat.LanguageMenu});
            Inspect("plan-score",dead with{SpectatorMode=2,Score=true});
        }
        Press(0x42,0x34,0x32);
        var purchase=game.Snapshot();
        Check(purchase.Weapon.Id=="ak47"&&purchase.Notice.StartsWith("已购买"),"Chinese purchase failed");
        SetLanguage(0x61);
        Check(game.Snapshot().Notice.StartsWith("Куплено")&&purchase.Notice.StartsWith("已购买")&&game.Money==purchase.Money,"Existing purchase or earlier snapshot changed incorrectly");
        game.HurtPlayer(500,player);
        SetLanguage(0x63);
        Check(game.Dead&&game.Snapshot().SpectatorName.Contains("机器人"),"Dead player could not switch language");
        game.RestartRound(player,true);
        Check(game.Language==UiLanguage.Chinese,"Round restart reset language");
        // Holding fire while opening, using or dismissing the dialog must not fire.
        for(int i=0;i<155;i++)game.Step(.02,player,new());
        int shots=game.Shots;
        foreach(int key in new[]{L,0x35,0x31})
            game.Step(.02,player,new(Fire:true,Actions:new[]{key}));
        Check(game.Shots==shots&&game.Language==UiLanguage.Russian&&!game.MenuOpen,"Language menu leaked held fire");
        if(exportPath!=null)File.WriteAllText(exportPath,JsonSerializer.Serialize(samples));
        Console.WriteLine("LANGUAGE CHECKS PASSED: physical input, three locales (ru/en/zh), all menus, HUD, countdown, scores, purchase, death and spectator map.");
    }
}
