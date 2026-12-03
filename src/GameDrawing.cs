namespace CadDustLab;

// HUD/menu text is emitted as native CAD text with ISOCPEUR by the CAD adapter.
// Table outlines carry the actual AutoCAD lineweight value 30 = 0.30 mm.
public static class GameDrawing
{
    public static void Draw(List<ScreenPolygon> shapes,CombatSnapshot game,List<ScreenLabel> labels,List<ScreenStroke> strokes,bool draft=false)
    {
        if(game.Paused)game=game with{Menu=-1,Score=false};
        string Pick(string ru,string en,string? zh=null)=>game.Language.Pick(ru,en,zh);
        string Price(int amount)=>game.Language switch{UiLanguage.English=>$"${amount}",UiLanguage.Chinese=>$"${amount}",_=>$"{amount} $"};
        string selected=Pick("  [ВЫБРАНО]","  [SELECTED]");
        int ink=draft?DraftGeometry.White:0x171918,paper=draft?DraftGeometry.Black:0xf1f0e9;
        void Shape(int color,params double[] xy){var p=new V[xy.Length/2];for(int i=0;i<p.Length;i++)p[i]=new(xy[i*2],xy[i*2+1],0);shapes.Add(new(p,color));}
        void Rect(double x,double y,double w,double h,int color)=>Shape(color,x,y,x+w,y,x+w,y+h,x,y+h);
        void Text(double x,double y,string text,double size=21,int? color=null)=>labels.Add(new(new(x,y,90),text,size,color??ink));
        void Line(double x,double y,double x2,double y2)=>strokes.Add(new(new[]{new V(x,y,85),new V(x2,y2,85)},Color:ink));
        void Table(double x,double y,double w,double h)
        {
            Rect(x,y,w,h,paper);strokes.Add(new(new[]{new V(x,y,85),new V(x+w,y,85),new V(x+w,y+h,85),new V(x,y+h,85)},true,ink));
        }
        ViewModels.Draw(shapes,game);
        if(game.Scoped&&!game.Dead&&game.Weapon.Shape=="sniper")
        {
            // Opaque outside a circular optic; native white CAD reticle inside.
            const double radius=310;
            for(int i=0;i<96;i++)
            {
                double a=i*Math.PI/48,b=(i+1)*Math.PI/48;
                V Inner(double v)=>new(Math.Cos(v)*radius,Math.Sin(v)*radius,0);
                V Outer(double v){double c=Math.Cos(v),s=Math.Sin(v),r=Math.Min(800/Math.Max(.00001,Math.Abs(c)),450/Math.Max(.00001,Math.Abs(s)));return new(c*r,s*r,0);}
                shapes.Add(new(new[]{Inner(a),Outer(a),Outer(b),Inner(b)},DraftGeometry.Black));
                var p=Inner(a);var q=Inner(b);Line(p.X,p.Y,q.X,q.Y);
            }
            Line(-310,0,310,0);Line(0,-310,0,310);
            foreach(int x in new[]{-120,-60,60,120}){Line(x,-5,x,5);Line(-5,x,5,x);}
        }
        if(game.HitMarker)
        {
            int hit=draft?DraftGeometry.White:0x992923;
            Shape(hit,-16,-13,-13,-16,-4,-7,-7,-4);Shape(hit,16,-13,13,-16,4,-7,7,-4);
            Shape(hit,-16,13,-13,16,-4,7,-7,4);Shape(hit,16,13,13,16,4,7,7,4);
        }
        // Leave room for AutoCAD's floating command line at the bottom of the viewport.
        Table(-770,-390,1540,64);
        foreach(double x in new[]{-505d,-245,200,475})Line(x,-390,x,-326);
        Text(-750,-353,$"{Pick("Здоровье","Health","生命")}: {game.Health}");Text(-485,-353,$"{Pick("Броня","Armor","护甲")}: {game.Armor}");
        Text(-225,-351,game.Weapon.Name,19);Text(-225,-377,game.Reload>0?Pick("Перезарядка...","Reloading...","换弹中..."):game.Weapon.Shape=="knife"?Pick("Нож","Knife","匕首"):$"{Pick("Патроны","Ammo","弹药")}: {game.Ammo} / {game.Reserve}",18);
        Text(220,-353,$"{Pick("Деньги","Money","金钱")}: {Price(game.Money)}");Text(495,-353,$"{Pick("Убийства","Kills","击杀")}: {game.Kills}");
        Table(384,362,386,35);
        Text(398,371,game.Paused?Pick("F6, затем L — язык","F6, then L for language","按 F6 进入游戏，按 L 切换语言"):Pick("Нажмите L, чтобы сменить язык","Press L to change language","按 L 切换语言"),18);
        Text(-770,331,Pick("Синий — союзник, красный — враг","Blue — teammate, red — enemy","蓝色 — 队友，红色 — 敌人"),16,ink);
        if(game.Notice.Length>0&&!game.Score&&!game.Dead){Table(-770,-316,900,38);Text(-755,-304,game.Notice,15);}
        if(game.Rounds&&!game.Score&&game.Menu<0)
        {
            Table(-230,345,460,42);
            int seconds=(int)Math.Ceiling(game.Remaining);Text(-213,359,$"T {game.TWins} : {game.CtWins} CT    {Pick("РАУНД","ROUND")} {game.Round}    {seconds/60:00}:{seconds%60:00}",18);
            if(game.RoundResult.Length>0)
            {
                double left=game.Feed.Length>0?-380:-310;
                Table(left,235,620,75);Text(left+25,278,game.RoundResult,25);
                Text(left+25,250,Pick("Следующий раунд через 5 секунд","Next round in 5 seconds"),19);
            }
        }
        if(game.Feed.Length>0&&!game.Score&&game.Menu<0)
        {
            double h=game.Feed.Length*28+18;Table(260,350-h,510,h);
            for(int i=0;i<game.Feed.Length;i++)Text(273,326-i*28,game.Feed[i],17);
        }
        if(game.Menu==Combat.LanguageMenu&&!game.Score)
        {
            Table(-520,-90,1040,390);Text(-490,255,Pick("ЯЗЫК","LANGUAGE / 语言","语言选择"),28);Line(-520,230,520,230);
            string[] names=game.Language switch
            {
                UiLanguage.Russian=>new[]{"1  Русский","2  English","3  中文（简体）"},
                UiLanguage.English=>new[]{"1  Russian","2  English","3  Chinese (Simplified)"},
                _=>new[]{"1  俄语 Russian","2  英语 English","3  中文（简体）"}
            };
            Text(-490,178,names[0]+(game.Language==UiLanguage.Russian?selected:""),24);
            Text(-490,126,names[1]+(game.Language==UiLanguage.English?selected:""),24);
            Text(-490,74,names[2]+(game.Language==UiLanguage.Chinese?selected:""),24);
            Text(-490,-30,Pick("0 / L / Esc — закрыть","0 / L / Esc — close","0 / L / Esc — 关闭"),18);
        }
        if(game.Menu==7&&!game.Score)
        {
            Table(-520,-60,1040,350);Text(-490,245,Pick("ВЫБОР КОМАНДЫ","CHOOSE TEAM","选择队伍"),28);Line(-520,220,520,220);
            Text(-490,165,Pick("1  ТЕРРОРИСТЫ — T","1  TERRORISTS — T","1  恐怖分子 — T")+(game.PlayerTeam==Team.T?selected:""),24);
            Text(-490,112,Pick("2  СПЕЦНАЗ — CT","2  COUNTER-TERRORISTS — CT","2  反恐精英 — CT")+(game.PlayerTeam==Team.CT?selected:""),24);
            Text(-490,48,Pick("Смена команды начнёт новый раунд. Боты выровняют составы 5 на 5.","Switching teams starts a new round. Bots balance the teams to 5 vs 5.","换队将开始新回合，机器人会自动平衡为 5 对 5。"),18);
            Text(-490,-20,Pick("M / Esc — закрыть. F6 — отпустить управление","M / Esc — close. F6 — release controls","M / Esc — 关闭。F6 — 释放控制"),18);
        }
        if(game.Menu==6&&!game.Score)
        {
            Table(-520,-70,1040,380);Text(-490,270,Pick("СЛОЖНОСТЬ БОТОВ","BOT DIFFICULTY","机器人难度"),28);Line(-520,250,520,250);
            for(int i=0;i<Combat.BotSkills.Length;i++)
            {var s=Combat.BotSkills[i];Text(-490,208-i*47,$"{i+1}  {Pick(s.Name,s.EnglishName,s.ChineseName)}"+(i==game.Difficulty?selected:""),24);}
            Text(-490,-10,Pick("Меняются реакция, точность, очереди и преследование","Changes reaction time, accuracy, bursts and pursuit","改变反应速度、精度、连发与追击"),18);
            Text(-490,-45,Pick("H / Esc — закрыть. F6 — отпустить управление","H / Esc — close. F6 — release controls","H / Esc — 关闭。F6 — 释放控制"),18);
        }
        if(game.Menu>=0&&game.Menu<6&&!game.Score)
        {
            var weapons=Combat.Catalog.Where(w=>w.Category==game.Menu).ToArray();
            string[] rows=game.Menu==0?game.Language switch
            {
                UiLanguage.English=>new[]{"1  Pistols","2  Shotguns","3  Submachine guns","4  Rifles","5  Machine gun","6  Primary ammo","7  Pistol ammo","8  Kevlar vest"},
                UiLanguage.Chinese=>new[]{"1  手枪","2  霰弹枪","3  冲锋枪","4  步枪","5  机枪","6  主武器弹药","7  手枪弹药","8  防弹衣"},
                _=>new[]{"1  Пистолеты","2  Дробовики","3  Пистолеты-пулемёты","4  Винтовки","5  Пулемёт","6  Патроны основного оружия","7  Патроны пистолета","8  Бронежилет"}
            }:weapons.Select(w=>$"{w.MenuSlot}  {w.Name}").ToArray();
            string title=game.Menu switch{0=>Pick("ПОКУПКА ОРУЖИЯ","BUY WEAPONS","购买武器"),1=>Pick("ПИСТОЛЕТЫ","PISTOLS","手枪"),2=>Pick("ДРОБОВИКИ","SHOTGUNS","霰弹枪"),3=>Pick("ПИСТОЛЕТЫ-ПУЛЕМЁТЫ","SUBMACHINE GUNS","冲锋枪"),4=>Pick("ВИНТОВКИ","RIFLES","步枪"),_=>Pick("ПУЛЕМЁТ","MACHINE GUN","机枪")};
            double bottom=292-(rows.Length+3)*41;
            Table(-720,bottom,840,360-bottom);Line(-720,305,120,305);
            Text(-699,326,title,26);
            for(int i=0;i<rows.Length;i++)
            {
                double y=276-i*41;Text(-699,y,rows[i],22);Line(-720,y-13,120,y-13);
                if(game.Menu>0)Text(-40,y,game.Owned.Contains(weapons[i].Id)?Pick("Есть","Owned","已有"):Price(weapons[i].Price),20);
                else if(i==7)Text(-40,y,Price(650),20);
                else if(i is 5 or 6)
                {
                    int slot=i-5;var weapon=game.Owned.Length>slot?Combat.Catalog.FirstOrDefault(w=>w.Id==game.Owned[slot]):null;
                    if(weapon is not null)Text(-40,y,Price(weapon.Rule.Ammo.Price),20);
                }
            }
            Text(-699,bottom+54,game.Menu==0?Pick("0 / B / Esc  Закрыть","0 / B / Esc  Close","0 / B / Esc  关闭"):Pick("0  Назад     B / Esc  Закрыть","0  Back     B / Esc  Close","0  返回     B / Esc  关闭"),19);
            Text(-699,bottom+20,Pick($"Баланс: {game.Money} $. Патроны — отдельная покупка.",$"Balance: ${game.Money}. Ammo sold separately.",$"余额：{game.Money} 美元。弹药需单独购买。"),18);
        }
        if(game.Dead&&!game.Score&&game.Menu<0)
        {
            if(game.Rounds)
            {
                Table(-760,-310,1520,105);
                if(game.DeathCamera)
                {
                    Text(-742,-246,Pick("ВЫ УБИТЫ","YOU DIED","你已阵亡"),21);
                    Text(-742,-284,Pick($"Наблюдение через {game.DeathRemaining:F1} с | Удержать Space 1,2 с — новый раунд",
                        FormattableString.Invariant($"Spectating in {game.DeathRemaining:F1} s | Hold Space for 1.2 s to restart"),
                        $"观战将在 {game.DeathRemaining:F1} 秒后开始 | 按住 Space 1.2 秒重开回合"),19);
                }
                else
                {
                    string mode=game.SpectatorMode switch{0=>Pick("ЗА БОТОМ","CHASE CAM","跟随视角"),1=>Pick("СВОБОДНЫЙ ПОЛЁТ","FREE CAMERA","自由视角"),_=>Pick("ПЛАН","MAP","地图")};
                    Text(-742,-246,$"{Pick("ВЫ УБИТЫ","YOU DIED","你已阵亡")} | {mode} | {game.SpectatorName}",21);
                    Text(-742,-284,Pick("Space — режим | ЛКМ / ПКМ — другой бот | Удержать Space 1,2 с — новый раунд","Space — camera | LMB / RMB — switch bot | Hold Space for 1.2 s to restart","Space — 切换视角 | 左键 / 右键 — 切换观察机器人 | 按住 Space 1.2 秒重开回合"),19);
                }
                if(game.RestartProgress>0)Rect(-742,-297,1480*game.RestartProgress,5,ink);
            }
            else{Table(-360,-60,720,130);Text(-325,22,Pick("ВЫ УБИТЫ","YOU DIED","你已阵亡"),32);Text(-325,-26,Pick("Возвращение через 3 секунды","Respawning in 3 seconds","3 秒后复活"),22);}
        }
        if(game.Score)
        {
            Table(-620,-310,1240,670);
            if(game.Freeze<=0||!game.Rounds)Text(-590,321,Pick("DUST 2 — ТАБЛИЦА СЧЁТА","DUST 2 — SCOREBOARD","DUST 2 — 计分板"),28);
            Text(-590,275,Pick("Игрок","Player","玩家"),22);Text(60,275,Pick("Убийства","Kills","击杀"),22);Text(260,275,Pick("Смерти","Deaths","死亡"),22);Text(435,275,Pick("Состояние","Status","状态"),20);Line(-620,261,620,261);
            double y=226;
            foreach(bool enemy in new[]{false,true})
            {
                int heading=enemy?0xB5342B:0x235FA8;
                Text(-590,y,enemy?Pick("СПЕЦНАЗ — CT","COUNTER-TERRORISTS — CT","反恐精英 — CT"):Pick("ТЕРРОРИСТЫ — T","TERRORISTS — T","恐怖分子 — T"),23,heading);y-=39;
                foreach(var row in game.Scores.Where(r=>r.IsCt==enemy).OrderByDescending(r=>r.Kills))
                {
                    int rowColor=row.IsCt==(game.PlayerTeam==Team.CT)?0x235FA8:0xB5342B;
                    Text(-570,y,row.Name,20,rowColor);Text(90,y,row.Kills.ToString(),20);Text(290,y,row.Deaths.ToString(),20);Text(435,y,row.Dead?Pick("Убит","Dead","阵亡"):Pick("В игре","Alive","存活"),20);
                    Line(-620,y-11,620,y-11);y-=32;
                }
                y-=24;
            }
            Text(-590,-285,Pick("Tab — удерживать для просмотра","Hold Tab to view the scoreboard","按住 Tab 查看计分板"),18);
            Text(-590,-305,Pick("Синий — союзник, красный — враг","Blue — teammate, red — enemy","蓝色 — 队友，红色 — 敌人"),17);
        }
        // Draw last so preparation remains visible above B/Tab menus. The number
        // pulses twice per second while a continuous bar makes progress obvious.
        if(game.Rounds&&game.Freeze>0&&!game.Paused)
        {
            // Scoreboard header is replaced by the countdown; do not cover rows.
            if(game.Score)
            {
                Text(-590,321,Pick($"ПОДГОТОВКА РАУНДА — {Math.Ceiling(game.Freeze):0} СЕК. ДО СТАРТА",$"ROUND STARTS IN {Math.Ceiling(game.Freeze):0} S",$"回合准备 — {Math.Ceiling(game.Freeze):0} 秒后开始"),28);
                Rect(-590,305,1180*Compat.Clamp(game.Freeze/3,0,1),4,ink);
            }
            else
            {
            double offset=game.Menu>=6?-400:0;
            Table(180,152+offset,590,145);
            Text(198,265+offset,Pick("ПОДГОТОВКА РАУНДА","ROUND WARMUP","回合准备"),23);
            int color=(int)(game.Freeze*4)%2==0?ink:(draft?0x707070:0x909090);
            labels.Add(new(new(205,207+offset,90),Math.Ceiling(game.Freeze).ToString("0"),46,color));
            Text(270,230+offset,Pick("СЕК. ДО СТАРТА","SECONDS TO START","秒后开始"),20);Text(270,198+offset,Pick("B — ПОКУПКА","B — BUY","B — 购买"),20);
            Rect(198,166+offset,552*Compat.Clamp(game.Freeze/3,0,1),5,ink);
            }
        }
        if(game.Paused)
        {
            Table(-340,80,680,125);Text(-315,160,Pick("ПАУЗА — УПРАВЛЕНИЕ AUTOCAD","PAUSED — AUTOCAD CONTROLS","已暂停 — AutoCAD 操作"),25);
            Text(-315,117,Pick("F6 — ВОЙТИ В ИГРУ","F6 — ENTER GAME","F6 — 进入游戏"),25);
        }
    }
}
