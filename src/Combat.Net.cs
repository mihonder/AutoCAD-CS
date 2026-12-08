namespace CadDustLab;

/// <summary>
/// 局域网：主机权威模拟 + 客机接管机器人的全部宿主侧逻辑。
/// 传输层在 <see cref="CadDustLab.Net"/>，这里只放「网络输入如何驱动游戏状态」。
/// </summary>
public sealed partial class Combat
{
    // ── 弹道 ──
    private readonly List<Tracer> tracers=new();
    /// <summary>最多保留 32 条弹道，超出丢最旧的；渲染与快照各自按时间过滤。</summary>
    private void AddTracer(V from,V to,bool bright){if(tracers.Count>=32)tracers.RemoveAt(0);tracers.Add(new Tracer(from,to,Time,bright));}
    /// <summary>
    /// 枪口位置：从眼位往「朝向 + 右手侧 + 稍下」偏移。
    /// 弹道起点留在镜头中心附近，看起来才像从枪口射出。
    /// </summary>
    private static V Muzzle(V eye,double yaw,V dir,double forward,double side,double drop)
        =>eye+dir*forward+new V(Math.Cos(yaw),-Math.Sin(yaw),0)*side-new V(0,0,drop);
    /// <summary>武器 Shape → 手上模型编码（0 步枪类 1 手枪 2 刀）。快照序列化与绘制层共用这套取值。</summary>
    public static int GunCode(string? shape)=>shape switch{"pistol"=>1,"knife"=>2,"hands"=>3,_=>0};
    /// <summary>机器人换弹进度（0 = 没换弹，0~1 = 进行中），客机换弹动画用它。</summary>
    private double BotReload(Bot b)
    {
        if(b.ReloadUntil<=Time)return 0;
        var spec=SpecOf(b.WeaponId);
        double duration=spec.Reload<=0?.01:spec.Reload;
        return Compat.Clamp(1-(b.ReloadUntil-Time)/duration,0,1);
    }
    private static WeaponSpec SpecOf(string id)=>Catalog.FirstOrDefault(w=>w.Id==id)??Catalog[0];

    // ── 远程玩家（没有接管任何机器人时的独立身体） ──
    public sealed class RemotePlayer
    {
        public int Id;public Player Body=null!;public double Health=100;public bool Alive=true;
        public string WeaponId="ak47";public bool IsCt;public double NextShot;public int Money=16000;
    }
    public readonly List<RemotePlayer> Remotes=new();

    /// <summary>当前这一帧的本机玩家（远端伤害要复用到 HurtPlayer 的死亡处理）。</summary>
    private Player? activePlayer;

    public RemotePlayer RemoteFor(int id)
    {
        foreach(var r in Remotes)if(r.Id==id)return r;
        var remote=new RemotePlayer{Id=id,Body=new Player(scene),IsCt=PlayerTeam!=Team.CT};
        remote.Body.Place(scene,scene.Position(0));
        Remotes.Add(remote);return remote;
    }

    /// <summary>主机把这个客机绑到一个同队存活机器人上（随机挑），返回 bot 的 Id；没有可用 bot 返回 0。</summary>
    public int BindRemote(int clientId,int team)
    {
        if(clientId<=0)return 0;
        UnbindRemote(clientId);
        var candidates=Bots.Where(b=>b.Alive&&b.RemoteClient==0&&(b.IsCt==(team==0))).ToList();
        if(candidates.Count==0)return 0;
        var pick=candidates[random.Next(candidates.Count)];
        pick.RemoteClient=clientId;
        pick.Money=16000;pick.Owned.Clear();pick.PrimaryId="";pick.SecondaryId="";pick.LastBuy="";
        return pick.Id;
    }

    /// <summary>主机解除客机对机器人的接管，机器人交还 AI。</summary>
    public void UnbindRemote(int clientId)
    {
        foreach(var bot in Bots)
            if(bot.RemoteClient==clientId)
            {
                bot.RemoteClient=0;bot.Body=null;bot.TargetId=0;bot.Path.Clear();bot.RepathAt=Time;
            }
    }

    public Bot? RemoteBot(int clientId)=>clientId<=0?null:Bots.FirstOrDefault(b=>b.RemoteClient==clientId);

    /// <summary>
    /// 主机处理客机的购买动作（客机本地不跑 Combat，B 菜单的账全在这里算）。
    /// code &gt;= 0 = Catalog 下标买枪；-1 主武器弹药；-2 手枪弹药；-3 防弹衣；-4 再次购买上次的枪。
    /// code 来自网络包，必须在这里做范围 / 归属 / 存活 / 价格 / 重复校验，任一不满足直接拒绝。
    /// </summary>
    public bool RemoteBuy(int clientId,int code)
    {
        if(clientId<=0||code<-4||code>=Catalog.Length)return false;
        var bot=RemoteBot(clientId);
        if(bot is null||!bot.Alive)return false;
        if(code==-3)
        {
            // 防弹衣价格与菜单 B-8 一致
            const int armorPrice=650;
            if(bot.Armor>=100)return false;
            if(bot.Money<armorPrice)return false;
            bot.Money-=armorPrice;bot.Armor=100;
            return true;
        }
        if(code==-4)
        {
            int last=Array.FindIndex(Catalog,w=>w.Id==bot.LastBuy);
            return last<0?false:RemoteBuy(clientId,last);
        }
        if(code is -1 or -2)
        {
            string ammoId=code==-1?bot.PrimaryId:bot.SecondaryId;
            if(ammoId.Length==0)return false;
            var ammo=SpecOf(ammoId).Rule.Ammo;
            if(bot.ReserveAmmo>=ammo.Limit)return false;
            if(bot.Money<ammo.Price)return false;
            bot.Money-=ammo.Price;
            bot.ReserveAmmo=Math.Min(ammo.Limit,bot.ReserveAmmo+ammo.Pack);
            return true;
        }
        var spec=Catalog[code];
        if(spec.Category<=0)return false;
        if(bot.Owned.Contains(spec.Id))return false;
        if(bot.Money<spec.Price)return false;
        bot.Money-=spec.Price;
        bot.Owned.Add(spec.Id);
        if(spec.Category==1)bot.SecondaryId=spec.Id;else bot.PrimaryId=spec.Id;
        bot.WeaponId=spec.Id;bot.LastBuy=spec.Id;
        bot.Magazine=spec.Magazine;
        bot.ReserveAmmo=spec.Magazine*2;
        bot.ReloadUntil=0;bot.Zoom=0;
        return true;
    }

    /// <summary>主机每帧调用：应用远程输入（移动 + 开火），命中判定在主机做。</summary>
    public void ApplyRemote(int id,double forward,double strafe,bool walk,double yaw,double pitch,bool fire,bool jump,bool duck,double dt,bool reload=false,bool aim=false)
    {
        if(dt<=0)return;
        // 开局冻结期 / 回合结算期客机同样不许动（本机走 CanMove 挡住了，客机输入是在主机侧直接驱动身体的）
        if(!CanFight)return;
        if(RemoteBot(id) is { } remote){ApplyRemoteBot(remote,forward,strafe,walk,yaw,pitch,fire,jump,duck,dt,reload,aim);return;}
        var r=RemoteFor(id);
        if(!r.Alive){r.Alive=true;r.Health=100;r.Body.Place(scene,scene.Position(0));}
        r.Body.ForceLook(yaw,pitch);
        r.Body.Move(scene,forward,strafe,walk,dt,250,jump,duck);
        if(!fire||Time<r.NextShot)return;
        r.NextShot=Time+.12;
        var spec=SpecOf(r.WeaponId);
        var eye=r.Body.Eye;
        var direction=new V(Math.Sin(yaw)*Math.Cos(pitch),Math.Cos(yaw)*Math.Cos(pitch),Math.Sin(pitch));
        var end=eye+direction*spec.Range;
        double fraction=scene.Trace(eye,end);double hit=fraction;Bot? victim=null;
        foreach(var bot in Bots.Where(b=>b.Alive&&b.IsCt!=r.IsCt)){double t=HitBox(eye,end,bot.Eye);if(t<hit){hit=t;victim=bot;}}
        bool hostMate=!Dead&&(PlayerTeam==Team.CT)==r.IsCt;
        double playerHit=Dead||hostMate?double.PositiveInfinity:HitBox(eye,end,lastEye);
        var point=eye+(end-eye)*Math.Max(0,hit-.0003);
        if(playerHit<=hit){if(!Dead&&!hostMate&&activePlayer is { } host)HurtPlayer(Math.Max(1,(int)spec.Damage),host);}
        else if(victim is not null)Damage(victim,spec.Damage,false,point,null,r.IsCt?1:0);
        else if(fraction<1)AddImpact(new(point,Time,false));
        var muzzle=Muzzle(eye,yaw,direction,14,7,8);
        AddImpact(new(muzzle,Time,false));
        AddTracer(muzzle,point,spec.Shape=="sniper");
    }

    /// <summary>被客机接管的身体按客机输入走：移动、换弹、开火命中都在主机判定。</summary>
    private void ApplyRemoteBot(Bot bot,double forward,double strafe,bool walk,double yaw,double pitch,bool fire,bool jump,bool duck,double dt,bool reload=false,bool aim=false)
    {
        if(!bot.Alive)return;
        // 开镜只在「按下」那一包翻一档：按住期间每包都翻会让一次点击连跳好几档
        if(aim&&!bot.AimHeld)
        {
            var zoomSpec=SpecOf(bot.WeaponId);
            bot.Zoom=zoomSpec.Id switch{
                "awp" or "scout" or "g3sg1"=>(bot.Zoom+1)%3,
                "aug" or "sg552"=>(bot.Zoom+1)%2,
                _=>0};
        }
        bot.AimHeld=aim;
        var body=bot.Body??=new Player(scene);
        // 新建 / 重生后把身体对齐到 bot 的眼睛位置，否则会从原点滑回来
        if((body.Eye-bot.Eye).Length>.5)body.Place(scene,bot.Eye,yaw);
        body.ForceLook(yaw,pitch);
        body.Move(scene,forward,strafe,walk,dt,bot.IsCt?230:221,jump,duck);
        bot.Eye=body.Eye;bot.Heading=yaw;bot.Speed=body.Speed;bot.WalkPhase=body.WalkPhase;
        // 不许别人「站在客机身上」：镜头贴在眼位，别人贴上来会穿模。
        // 每帧把接管的身体从最近的人身上推开，留 44 的余量（真人 / 机器人都算）。
        {
            V other=default;double best=1e9;
            foreach(var n in Bots)
            {
                if(!n.Alive||n==bot)continue;
                double d=(n.Eye-bot.Eye).Length;if(d<best){best=d;other=n.Eye;}
            }
            if(!Dead){double d=(lastEye-bot.Eye).Length;if(d<best){best=d;other=lastEye;}}
            const double minGap=44;
            if(best<minGap&&best>1e-3)
            {
                var away=new V(bot.Eye.X-other.X,bot.Eye.Y-other.Y,0);
                double len=Math.Sqrt(away.X*away.X+away.Y*away.Y);
                away=len<1e-3?new V(1,0,0):new V(away.X/len,away.Y/len,0);
                body.Place(scene,bot.Eye+away*(minGap-best),yaw);
                bot.Eye=body.Eye;bot.Speed=body.Speed;
            }
        }
        // 换弹：客机按 R 的意图随输入包上行；弹匣打空也要能自动接上
        if(Rounds&&bot.ReloadUntil>0&&Time>=bot.ReloadUntil)
        {
            int amount=Math.Min(30,bot.ReserveAmmo);bot.Magazine=amount;bot.ReserveAmmo-=amount;bot.ReloadUntil=0;
        }
        if(Rounds&&reload&&bot.ReloadUntil==0&&bot.Magazine<30&&bot.ReserveAmmo>0)
            bot.ReloadUntil=Time+SpecOf(bot.WeaponId).Reload;
        if(!fire||Time<bot.NextShot)return;
        if(Rounds&&bot.Magazine<=0)return;
        bot.NextShot=Time+.12;
        if(Rounds)bot.Magazine--;
        var spec=SpecOf(bot.WeaponId);
        var eye=bot.Eye;
        var direction=new V(Math.Sin(yaw)*Math.Cos(pitch),Math.Cos(yaw)*Math.Cos(pitch),Math.Sin(pitch));
        var end=eye+direction*spec.Range;
        double fraction=scene.Trace(eye,end);double hit=fraction;
        Bot? victim=null;
        // 没有队友伤害：同阵营的机器人与主机玩家都打不中
        bool myCt=bot.IsCt;
        foreach(var other in Bots)
        {
            if(!other.Alive||other==bot||other.IsCt==myCt)continue;
            double t=HitBox(eye,end,other.Eye);if(t<hit){hit=t;victim=other;}
        }
        bool hostIsMate=!Dead&&(PlayerTeam==Team.CT)==myCt;
        double playerHit=Dead||hostIsMate?double.PositiveInfinity:HitBox(eye,end,lastEye);
        var point=eye+(end-eye)*Math.Max(0,hit-.0003);
        if(playerHit<=hit){if(!Dead&&!hostIsMate&&activePlayer is { } host)HurtPlayer(Math.Max(1,(int)spec.Damage),host);}
        // 击杀方记成「这具身体」，客机小地图的红叉才判得出阵营
        else if(victim is not null)Damage(victim,spec.Damage,false,point,bot,myCt?1:0);
        else if(fraction<1)AddImpact(new(point,Time,false));
        var muzzle=Muzzle(eye,yaw,direction,14,7,8);
        AddImpact(new(muzzle,Time,false));
        AddTracer(muzzle,point,spec.Shape=="sniper");
    }

    /// <summary>广播给客机的快照：状态换成客机自己那具身体的，场景仍是主机权威。</summary>
    public CombatSnapshot SnapshotFor(int remoteId)
    {
        var s=Snapshot(true);
        var bot=RemoteBot(remoteId);
        if(bot is not null)
        {
            var botSpec=SpecOf(bot.WeaponId);
            return s with{Weapon=botSpec,Health=(int)Math.Max(0,bot.Health),Dead=!bot.Alive,Ammo=bot.Magazine,Reserve=bot.ReserveAmmo,Menu=-1,
                // 余额 / 护甲 / 已购武器也走快照，客机购买菜单与 HUD 才有真实数据
                Money=bot.Money,Armor=bot.Armor,
                Owned=new[]{bot.PrimaryId,bot.SecondaryId,"knife"}.Where(id=>id.Length>0).Concat(bot.Owned).Distinct().ToArray(),
                // 倍镜档位与对应视场回传，客机画面才会真的拉近
                ZoomLevel=bot.Zoom,Scoped=bot.Zoom>0,
                Fov=bot.Zoom==0?90:botSpec.Id switch{
                    "awp"=>bot.Zoom==1?40:10,"scout"=>bot.Zoom==1?40:15,"g3sg1"=>bot.Zoom==1?40:15,
                    "aug" or "sg552"=>55,_=>90},
                // 击杀播报里自己接管的那具身体显示成「Вы / You / 你」
                Feed=s.Feed.Select(f=>f.Replace($"{(bot.IsCt?"CT":"T")} {bot.Id:00}",Language.Pick("Вы","You","你"))).ToArray()};
        }
        var r=Remotes.FirstOrDefault(x=>x.Id==remoteId);
        if(r is null)return s;
        var spec=SpecOf(r.WeaponId);
        return s with{Weapon=spec,Health=(int)Math.Max(0,r.Health),Dead=!r.Alive,Ammo=30,Reserve=90,Money=r.Money,Menu=-1};
    }
}
