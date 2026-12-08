using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;
using Autodesk.AutoCAD.Runtime;
using Autodesk.AutoCAD.Colors;
using Acad=Autodesk.AutoCAD.ApplicationServices.Core.Application;
using Polyline=Autodesk.AutoCAD.DatabaseServices.Polyline;
using CadDustLab.Net;

namespace CadDustLab;
public class Commands
{
    private static Walk? walk;
    private const string CommandGroup="CS16_V121";
    [CommandMethod(CommandGroup,"CS16STOP121",CommandFlags.Modal)] public void DraftStop()=>Stop();
    [CommandMethod(CommandGroup,"CS16",CommandFlags.Modal)] public void CombatVersion()=>Launch(true,true);
    [CommandMethod(CommandGroup,"CS16V121",CommandFlags.Modal)] public void CompatibleVersion()=>Launch(true,true);
    [CommandMethod(CommandGroup,"CS16REPORT",CommandFlags.Modal)] public void Report()=>walk?.Report();
    private static void Launch(bool interactive,bool posted)
    {
        if(!HostCompatibility.Check())return;
        walk?.Dispose();walk=null;
        try{var next=new Walk(Acad.DocumentManager.MdiActiveDocument,interactive,posted);next.Start();walk=next;}
        catch(System.Exception ex)
        {
            BestEffort.Run(()=>BestEffort.WriteLater(Path.Combine(HostCompatibility.LogDirectory,"startup.error.txt"),ex.ToString()));
            Acad.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\nCS16 start failed: "+ex.Message+". Details: %LOCALAPPDATA%/CS16/logs/v1.2.1.\n");
        }
    }
    [CommandMethod(CommandGroup,"CS16STOP",CommandFlags.Modal)] public void Stop(){walk?.Dispose();walk=null;}
    [CommandMethod(CommandGroup,"CS16PAUSE",CommandFlags.Modal)] public void Pause(){walk?.TogglePause();}
    [CommandMethod(CommandGroup,"CS16RESUME",CommandFlags.Modal)] public void Resume(){walk?.Resume();}
    [CommandMethod(CommandGroup,"CS16START",CommandFlags.Modal)] public void Start()
    {
        if(walk is not null){walk.Resume();return;}
        Acad.DocumentManager.MdiActiveDocument?.Editor.WriteMessage("\nCS16: load the game with CS16 first, then press F6 or enter CS16START.\n");
    }
}

// Every native wrapper is created, used and disposed on the CAD UI thread.
internal sealed class NativeBatch:IDisposable
{
    internal readonly Point3dCollection Points;
    internal readonly IntegerCollection Faces;
    internal readonly FaceData FaceData=new();
    internal readonly EdgeData EdgeData=new();
    internal NativeBatch(VectorChunk batch,FrameDiagnostics diagnostics)
    {
        var points=new Point3d[batch.Vertices.Length];
        using(diagnostics.Measure("convert_point_values"))
            for(int i=0;i<points.Length;i++){var p=batch.Vertices[i];points[i]=new(p.X,p.Y,p.Z);}
        using(diagnostics.Measure("native_collections")){Points=new Point3dCollection(points);Faces=new IntegerCollection(batch.Faces);}
        var colors=new EntityColor[batch.Colors.Length];
        using(diagnostics.Measure("native_colors"))
        {
            for(int i=0;i<colors.Length;i++){int c=batch.Colors[i];colors[i]=new((byte)(c>>16),(byte)(c>>8),(byte)c);}
            FaceData.SetTrueColors(colors);EdgeData.SetVisibility(new byte[batch.Colors.Length*3]);
        }
    }
    public void Dispose()=>Points.Dispose(); // Other batch fields are managed arrays/containers.
}
internal sealed class Painter:DrawableOverrule
{
    private readonly Polyline anchor;
    private readonly FrameDiagnostics diagnostics;
    private NativeBatch[] batches=Array.Empty<NativeBatch>();
    internal long DrawCalls;
    internal string HudText="";
    internal int HudSize=4;
    private ScreenLabel[] labels=Array.Empty<ScreenLabel>();
    private ScreenStroke[] strokes=Array.Empty<ScreenStroke>();
    private readonly Dictionary<(double Height,bool Cjk),TextStyle> fonts=new();
    private TextStyle Font(double height,string text)
    {
        height=Math.Round(height*2)/2; // Bound the native font cache for scaled dynamic labels.
        bool cjk=text.Any(c=>c is >= '\u2e80' and <= '\u9fff' or >= '\uff00' and <= '\uffef');
        var key=(height,cjk);
        if(fonts.TryGetValue(key,out var style))return style;
        string folder=Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
        string file=Path.Combine(folder,"isocpeur.ttf");
        // ISOCPEUR has no Chinese glyphs. Use an installed Unicode font for
        // Chinese labels; keep the original CAD lettering for Russian/English.
        // Japanese MS Gothic does not cover the Simplified Chinese UI strings.
        if(cjk)file=HostCompatibility.ChineseFont??file;
        style=new TextStyle{FileName=File.Exists(file)?file:"isocp.shx",TextSize=height,XScale=1};
        _=style.LoadStyleRec;fonts.Add(key,style);return style;
    }
    internal Painter(Polyline anchor,FrameDiagnostics diagnostics){this.anchor=anchor;this.diagnostics=diagnostics;SetCustomFilter();}
    internal void Replace(VectorBatch values)
    {
        var next=new List<NativeBatch>(values.Chunks.Length);
        try{using(diagnostics.Measure("native_convert_frame"))foreach(var chunk in values.Chunks)next.Add(new NativeBatch(chunk,diagnostics));}
        catch{foreach(var item in next)item.Dispose();throw;}
        var old=batches;batches=next.ToArray();using(diagnostics.Measure("native_dispose_frame"))foreach(var item in old)item.Dispose();
        labels=values.Labels;strokes=values.Strokes;
    }
    internal void Clear(){foreach(var item in batches)item.Dispose();batches=Array.Empty<NativeBatch>();foreach(var font in fonts.Values)font.Dispose();fonts.Clear();}
    public override bool IsApplicable(RXObject subject)=>subject.UnmanagedObject==anchor.UnmanagedObject;
    public override int SetAttributes(Drawable drawable,DrawableTraits traits)=>base.SetAttributes(drawable,traits)|(int)DrawableAttributes.RegenDraw;
    public override bool WorldDraw(Drawable drawable,WorldDraw wd)
    {
        using var draw=diagnostics.Measure("world_draw");
        if(batches.Length==0)return true;
        wd.SubEntityTraits.FillType=FillType.FillAlways;
        using(diagnostics.Measure("geometry_shell_frame"))foreach(var batch in batches)wd.Geometry.Shell(batch.Points,batch.Faces,batch.EdgeData,batch.FaceData,null!,false);
        using(diagnostics.Measure("cad_text_tables"))
        {
            foreach(var stroke in strokes)
            {
                wd.SubEntityTraits.TrueColor=new EntityColor((byte)(stroke.Color>>16),(byte)(stroke.Color>>8),(byte)stroke.Color);
                wd.SubEntityTraits.LineWeight=(LineWeight)stroke.Weight;
                var source=stroke.Closed?stroke.Points.Concat(new[]{stroke.Points[0]}):stroke.Points;
                using var points=new Point3dCollection(source.Select(p=>new Point3d(p.X,p.Y,p.Z)).ToArray());
                wd.Geometry.Polyline(points,Vector3d.ZAxis,IntPtr.Zero);
            }
            wd.SubEntityTraits.LineWeight=LineWeight.LineWeight000;
            foreach(var label in labels)
            {
                wd.SubEntityTraits.TrueColor=new EntityColor((byte)(label.Color>>16),(byte)(label.Color>>8),(byte)label.Color);
                wd.Geometry.Text(new(label.Position.X,label.Position.Y,label.Position.Z),Vector3d.ZAxis,Vector3d.XAxis,label.Text,true,Font(label.Height,label.Text));
            }
            if(HudText.Length>0)
            {
                wd.SubEntityTraits.TrueColor=new EntityColor(16,16,16);
                using var points=new Point3dCollection(new[]{new Point3d(-800,400,99),new Point3d(800,400,99),new Point3d(800,450,99),new Point3d(-800,450,99)});
                wd.Geometry.Polygon(points);wd.SubEntityTraits.TrueColor=new EntityColor(230,230,230);
                double size=18*Combat.InterfaceScale(HudSize);
                if(HudSize!=4)size=Math.Min(size,1540/Math.Max(1,HudText.Sum(c=>c>0x2e80?1.0:char.IsWhiteSpace(c)?.3:.55)));
                wd.Geometry.Text(new(-775,416,100),Vector3d.ZAxis,Vector3d.XAxis,HudText,true,Font(size,HudText));
            }
        }
        DrawCalls++;return true;
    }
}
internal sealed record RenderRequest(int Generation,double Time,CameraPose? Camera,long Stamp,CombatSnapshot? Combat=null);
internal sealed record PreparedFrame(RenderRequest Request,VectorBatch Batch,int Polygons,double BuildMs);

internal sealed class Walk:IDisposable
{
    // Only used if the host refuses removal. Keep those wrappers alive until
    // process exit; a finalizer must not free a drawable still held by AutoCAD.
    private static readonly List<(Polyline Anchor,Painter Painter)> retainedDrawables=new();
    private readonly Document doc;
    private readonly ViewTableRecord savedView;
    private readonly object savedGrid,savedCursor,savedUcs,savedLineweight,savedCursorType,savedPickbox;
    private bool cursorSuppressed;
    private readonly Polyline anchor=new(4);
    private readonly Painter painter;
    private readonly Scene scene;
    private readonly FrameDiagnostics diagnostics;
    private readonly bool posted;
    private MessagePulse? pulse;
    private readonly Player? player;
    private Combat? combat;
    private readonly CameraSmoother camera=new();
    private InputCapture? input;
    private LatestWorker<RenderRequest,PreparedFrame>? worker;
    private readonly bool savedOverruling;
    private readonly IntegerCollection viewports=new();
    private readonly System.Windows.Forms.Timer timer=new(){Interval=8};
    private readonly Stopwatch clock=new();
    private readonly List<double> uiCosts=new(),buildCosts=new(),inputIntervals=new(),ages=new(),presentCosts=new();
    private readonly int[] initialGc={GC.CollectionCount(0),GC.CollectionCount(1),GC.CollectionCount(2)};
    private Task? reportTask;
    private double last,gameTime,lastReport,activeWallSeconds;
    private bool requestCapture,lastCaptured;
    private int frames,peak,generation;
    // 局域网：客机侧状态（阵营选择 / 购买菜单按键边沿）
    private int clientTeam=255,lastClientDigits;
    private bool clientTeamMenu,lastBDown;
    private bool disposed,finished,registered,added,autoPaused,inTick;
    private string DirectoryPath=>HostCompatibility.LogDirectory;
    internal Walk(Document document,bool interactive,bool posted)
    {
        this.posted=posted;diagnostics=new((posted?"pulse24-":"timer-")+(interactive?"play":"walk"));
        doc=document;savedView=doc.Editor.GetCurrentView();savedGrid=Acad.GetSystemVariable("GRIDMODE");
        savedCursor=Acad.GetSystemVariable("CURSORSIZE");savedUcs=Acad.GetSystemVariable("UCSICON");savedOverruling=Overrule.Overruling;
        savedLineweight=Acad.GetSystemVariable("LWDISPLAY");
        savedCursorType=Acad.GetSystemVariable("CURSORTYPE");savedPickbox=Acad.GetSystemVariable("PICKBOX");
        var asm=typeof(Scene).Assembly;
        using var stream=asm.GetManifestResourceStream(asm.GetManifestResourceNames().Single(x=>x.EndsWith("scene.json")))!;
        using var reader=new StreamReader(stream);scene=new Scene(reader.ReadToEnd());
        if(interactive){player=new Player(scene);combat=new Combat(scene,rounds:true);combat.RestartRound(player);}
        anchor.AddVertexAt(0,new(-800,-450),0,0,0);anchor.AddVertexAt(1,new(800,-450),0,0,0);
        anchor.AddVertexAt(2,new(800,450),0,0,0);anchor.AddVertexAt(3,new(-800,450),0,0,0);anchor.Closed=true;
        painter=new Painter(anchor,diagnostics);
    }
    private PreparedFrame Prepare(RenderRequest request)
    {
        long stamp=Stopwatch.GetTimestamp();Frame frame;
        using(diagnostics.Measure("scene_projection",false))frame=scene.Render(request.Time,request.Camera,request.Combat);
        VectorBatch batch;using(diagnostics.Measure("vector_pack",false))batch=VectorBatch.Build(frame);
        Volatile.Write(ref diagnostics.LatestPrepared,Stopwatch.GetTimestamp());
        return new(request,batch,frame.Polygons.Count,Compat.Elapsed(stamp).TotalMilliseconds);
    }
    internal void Start()
    {
        try
        {
            ResetGameView();
            Acad.SetSystemVariable("GRIDMODE",0);Acad.SetSystemVariable("CURSORSIZE",1);Acad.SetSystemVariable("UCSICON",0);Acad.SetSystemVariable("LWDISPLAY",(short)1);
            Overrule.AddOverrule(RXObject.GetClass(typeof(Polyline)),painter,false);registered=true;Overrule.Overruling=true;
            painter.Replace(Prepare(new(0,0,player?.Camera,Stopwatch.GetTimestamp(),RenderSnapshot(true))).Batch);
            if(combat is not null)painter.HudText=combat.Language.Hud(false);
            added=TransientManager.CurrentTransientManager.AddTransient(anchor,TransientDrawingMode.DirectShortTerm,129,viewports);
            if(!added)throw new InvalidOperationException("AutoCAD rejected the transient drawable");
            worker=new(Prepare);timer.Tick+=Tick;
            Acad.DocumentManager.DocumentToBeDestroyed+=OnDocumentClosing;Acad.EnterModal+=OnModal;Acad.LeaveModal+=OnLeaveModal;Acad.BeginQuit+=OnQuit;
            if(player is not null)
            {
                input=new InputCapture(doc.Window.Handle){Diagnostics=diagnostics};requestCapture=false;
                doc.Editor.WriteMessage("\nCS16 v1.2.1: press F6 or enter CS16START to start playing. F6 releases controls. WASD move, Shift walk, Space jump, Ctrl crouch, B buy. H settings: 1 difficulty, 2 bot count, 3 team outlines, 4 interface size (1-4), 5 language, 6 mouse sensitivity. L then 1/2/3: Russian/English/Chinese. Hold Esc to release controls. CS16STOP restores drawing.\n");
            }
            pulse=new(diagnostics,()=>Tick(null,EventArgs.Empty)){DrivesFrames=posted};
            clock.Start();if(!posted)timer.Start();doc.Editor.UpdateScreen();
        }
        catch{Dispose();throw;}
    }
    private void OnDocumentClosing(object sender,DocumentCollectionEventArgs e){if(e.Document==doc)Dispose();}
    private void OnModal(object? sender,EventArgs e){if(input is not null){input.Suspended=true;input.Release("dialog opened");}}
    private void OnLeaveModal(object? sender,EventArgs e){if(input is not null)input.Suspended=false;}
    private void OnQuit(object? sender,EventArgs e)=>Dispose();
    internal void Resume(){if(!disposed&&input is not null)requestCapture=true;}
    internal void TogglePause()
    {
        if(disposed||finished)return;
        if(input is not null){if(input.Captured)input.Release("paused");else requestCapture=true;return;}
        autoPaused=!autoPaused;
        if(autoPaused){timer.Stop();if(pulse is not null)pulse.DrivesFrames=false;clock.Stop();generation++;}
        else{last=clock.Elapsed.TotalSeconds;clock.Start();if(posted)pulse!.DrivesFrames=true;else timer.Start();}
    }
    private void Tick(object? sender,EventArgs args)
    {
        if(disposed||finished||inTick)return;
        inTick=true;
        bool measuringActive=input is null||input.Captured||requestCapture,saveAfterTick=false;
        diagnostics.BeginTick(measuringActive);
        long tickStamp=Stopwatch.GetTimestamp();
        try
        {
            using(diagnostics.Measure("document_check"))if(Acad.DocumentManager.MdiActiveDocument!=doc){Dispose();return;}
            double now=clock.Elapsed.TotalSeconds,elapsed=now-last,dt=Compat.Clamp(elapsed,0,.08);last=now;
            bool wasActive=input is null||input.Captured;
            if(wasActive){Sample(inputIntervals,elapsed*1000);activeWallSeconds+=elapsed;}
            if(requestCapture){requestCapture=false;input?.Capture();}
            bool changed=false,active=input is null;
            CameraPose? pose=null;
            if(input is not null&&player is not null)
            {
                GameInput keys;
                using(diagnostics.Measure("input_poll"))keys=input.Read();active=input.Captured;changed=lastCaptured!=active;
                if(changed){generation++;camera.Reset();lastCaptured=active;player.StopMotion();if(active)ResetGameView();SetGameCursor(active);}
                if(changed&&!active)saveAfterTick=true;
                if(active)
                {
                    using var movement=diagnostics.Measure("collision_camera");
                    bool choosingLanguage=combat?.LanguageMenuInput(keys)==true;
                    // 局域网：客机不跑本地模拟，只上行输入并用主机快照同步位置；视角仍由本地鼠标控制
                    bool netClient=NetSession.IsClient;
                    var netSnapshot=NetSession.RenderSnapshot();
                    if(!netClient&&!choosingLanguage&&combat?.Menu!=Combat.SensitivityMenu&&keys.Actions?.Contains(0x74)==true){combat?.RestartRound(player,true);camera.Reset();generation++;}
                    if(netClient)
                    {
                        if(!(netSnapshot?.Dead??false)){double scale=(netSnapshot?.Fov??90)/90;player.Look(keys.Dx*scale,keys.Dy*scale);}
                    }
                    else if(!choosingLanguage&&combat is {Dead:false,MenuOpen:false})player.Look(keys.Dx*combat.MouseScale,keys.Dy*combat.MouseScale);
                    if(!choosingLanguage&&!netClient&&combat is {CanMove:true})
                    {
                        player.Move(scene,keys.Forward,keys.Strafe,keys.Walk,dt,combat.MaxSpeed,keys.Jump,keys.Duck);
                    }
                    else if(!netClient)player.StopMotion();
                    int oldRound=combat?.RoundNumber??0;bool wasDead=combat?.Dead??false,wasDeathCamera=combat?.DeathScene.Active??false;
                    if(netClient)keys=ClientTick(keys);
                    else using(diagnostics.Measure("combat_simulation"))combat?.Step(dt,player,keys);
                    if(combat?.RoundNumber!=oldRound||combat?.Dead!=wasDead||combat?.DeathScene.Active!=wasDeathCamera){camera.Reset();generation++;}
                    input.MenuOpen=netClient?BuyMenu.Open:combat?.MenuOpen??false;gameTime+=dt;
                    pose=netClient?camera.Follow(player.Camera,dt):camera.Follow(combat?.RenderCamera(player)??player.Camera,dt);
                    // 主机每帧：把客机输入喂给模拟，再把每个客机自己的快照单播出去
                    if(NetSession.IsHost&&combat is not null)
                    {
                        NetSession.ApplyHostInputs(combat);
                        NetSession.Publish(combat);
                    }
                    NetSession.PerfHostTick();
                }
                string hud=combat!.Language.Hud(active);
                if(NetSession.IsActive)hud+="  |  "+LanLabel();
                if(painter.HudText!=hud||painter.HudSize!=combat.InterfaceSize){painter.HudText=hud;painter.HudSize=combat.InterfaceSize;changed=true;}
            }
            if(worker?.TakeError() is { } error)throw new InvalidOperationException("Frame preparation failed",error);
            // Paused overlay is built once on state transition, not every tick.
            if(active||changed)worker?.Submit(new(generation,player is null?Math.Min(now,Scene.Duration):gameTime,pose??combat?.RenderCamera(player!),Stopwatch.GetTimestamp(),RenderSnapshot(!active)));
            var ready=worker?.Take();bool presented=false;
            if(ready is not null&&ready.Request.Generation==generation)
            {
                long stamp=Stopwatch.GetTimestamp();painter.Replace(ready.Batch);
                Present();Sample(presentCosts,Compat.Elapsed(stamp).TotalMilliseconds);
                Sample(buildCosts,ready.BuildMs);Sample(ages,Compat.Elapsed(ready.Request.Stamp).TotalMilliseconds);
                frames++;peak=Math.Max(peak,ready.Polygons);presented=true;
                if(player is null&&ready.Request.Time>=Scene.Duration)
                {
                    timer.Stop();if(pulse is not null)pulse.DrivesFrames=false;clock.Stop();worker?.Dispose();finished=true;Save("completed");
                }
            }
            if(changed&&!presented)Present();
            if(now-lastReport>=2){using(diagnostics.Measure("report_serialize"))ReportInput(false);lastReport=now;}
        }
        catch(System.Exception ex)
        {
            // Restore CAD first, even when logging, input release or one native
            // cleanup step fails. No path access is allowed to bypass Dispose.
            finished=true;Dispose();
            string failure=$"UTC {DateTime.UtcNow:O}; phase={diagnostics.CurrentPhase}; eye={player?.Eye}; crouched={player?.Crouched}; health={combat?.Health}; weapon={combat?.Weapon.Id}; round={combat?.RoundNumber}\n{ex}";
            BestEffort.Run(
                ()=>WriteLater(Path.Combine(DirectoryPath,"dust-async.error.txt"),failure),
                ()=>WriteLater(Path.Combine(DirectoryPath,$"error-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}.txt"),failure),
                ()=>Save("error"),
                ()=>doc.Editor.WriteMessage("\n"+(combat?.Language??UiLanguage.English).Pick(
                    "CS16 остановлен из-за ошибки. Журнал, если доступен: %LOCALAPPDATA%/CS16/logs/v1.2.1.",
                    "CS16 stopped after an error. Log, if writable: %LOCALAPPDATA%/CS16/logs/v1.2.1.",
                    "CS16 因错误停止。日志（若可写）：%LOCALAPPDATA%/CS16/logs/v1.2.1。")+"\n"));
        }
        finally
        {
            if(measuringActive){double ms=Compat.Elapsed(tickStamp).TotalMilliseconds;Sample(uiCosts,ms);diagnostics.Add("entire_active_callback",ms);}
            diagnostics.EndTick();inTick=false;
            if(saveAfterTick)Report();
        }
    }
    private void Present()
    {
        using(diagnostics.Measure("update_transient"))TransientManager.CurrentTransientManager.UpdateTransient(anchor,viewports);
        using(diagnostics.Measure("update_screen"))doc.Editor.UpdateScreen();
        input?.MaintainCursor();
    }
    private void ResetGameView()
    {
        // Refit the 1600x900 drawing after any pan/zoom/orbit performed while paused.
        // The pre-game savedView is independent and remains available for CS16STOP.
        using var view=doc.Editor.GetCurrentView();
        view.ViewDirection=Vector3d.ZAxis;view.Target=Point3d.Origin;view.CenterPoint=Point2d.Origin;
        view.ViewTwist=0;view.PerspectiveEnabled=false;view.Height=900;view.Width=1600;
        doc.Editor.SetCurrentView(view);
    }
    private void SetGameCursor(bool active)
    {
        if(cursorSuppressed==active)return;cursorSuppressed=active;
        Acad.SetSystemVariable("CURSORTYPE",active?(short)1:savedCursorType);
        Acad.SetSystemVariable("PICKBOX",active?(short)0:savedPickbox);
        input?.RefreshNativeCursor();
        doc.Editor.UpdateScreen();
    }
    internal void Report()=>BestEffort.Run(()=>diagnostics.Save(DirectoryPath));
    // ── 局域网：客机每帧 ──
    /// <summary>客机每帧：处理观战切人 / 购买菜单 / 阵营切换，然后把输入上行。</summary>
    private GameInput ClientTick(GameInput keys)
    {
        // 接管的机器人倒地后，左右键在快照的活人之间切镜头
        NetSession.SpectatorInput(keys.Fire,keys.Aim);
        if(NetSession.Watching)
        {
            if(NetSession.TrySpectatorView(out var watchEye,out var watchAnchor,out double watchYaw))
            {
                player!.SyncEye(ClampSpectatorEye(watchEye,watchAnchor));player.ForceLook(watchYaw,-.12);
            }
            return keys;
        }
        // 购买菜单：B 开关，1..5 分类，数字选枪，0 返回，6/7 弹药，8 护甲，9 上次的枪
        bool bKey=keys.Actions is not null&&Array.IndexOf(keys.Actions,0x42)>=0;
        if(bKey&&!lastBDown&&!(NetSession.RenderSnapshot()?.Dead??false)){BuyMenu.Toggle();lastClientDigits=0;}
        lastBDown=bKey;
        bool escKey=keys.Actions is not null&&Array.IndexOf(keys.Actions,27)>=0;
        if(BuyMenu.Open)
        {
            int digits=0;
            if(keys.Actions is not null)
                foreach(int actionKey in keys.Actions)
                    if(actionKey>=0x30&&actionKey<=0x39)digits|=1<<(actionKey-0x30);
            int fresh=digits&~lastClientDigits;
            lastClientDigits=digits;
            for(int digit=0;digit<10;digit++)
                if((fresh&(1<<digit))!=0)
                {
                    int buyAction=BuyMenu.Digit(digit);
                    if(buyAction!=-99)NetSession.RequestBuy(buyAction);
                }
            // Esc 关菜单；input.MenuOpen 已把菜单算作「菜单打开」，不会顺带触发暂停
            if(escKey)BuyMenu.Close();
            keys=default;
        }
        else lastClientDigits=0;
        // 阵营：M 开关面板，1 = T，2 = CT（与单机的队伍菜单一致）
        if(keys.Actions is not null)
            foreach(int actionKey in keys.Actions)
            {
                if(actionKey==0x4d){clientTeamMenu=!clientTeamMenu;continue;}
                if(!clientTeamMenu)continue;
                if(actionKey is 0x31 or 0x32)
                {
                    clientTeam=actionKey==0x31?1:0;
                    NetSession.RequestTeam(clientTeam);
                    clientTeamMenu=false;
                }
                else if(actionKey is 27 or 0x30)clientTeamMenu=false;
            }
        // 按 R 的换弹意图随输入包上行，由主机侧驱动接管的机器人换弹
        bool reloadKey=keys.Actions is not null&&Array.IndexOf(keys.Actions,0x52)>=0;
        NetSession.Language=combat?.Language??UiLanguage.English;
        NetSession.SendInput(keys,player!.Yaw,player.Pitch,clientTeam,reloadKey);
        // 镜头跟着主机分配给自己接管的那个机器人走；没分到就看观战视角
        int myBot=NetSession.AssignedBot;
        if(myBot>0&&NetSession.RemoteEye(myBot) is { } remoteEye)player.SyncEye(remoteEye);
        else if(NetSession.TrySpectatorView(out var freeEye,out var freeAnchor,out double freeYaw))
        {
            player.SyncEye(ClampSpectatorEye(freeEye,freeAnchor));player.ForceLook(freeYaw,-.12);
        }
        return keys;
    }
    /// <summary>观战机位从被跟随者眼位往外退，撞墙就把镜头收到墙前，避免整段穿进墙体。</summary>
    private V ClampSpectatorEye(V wanted,V anchor)
    {
        double t=scene.Trace(anchor,wanted);
        return t>=.999?wanted:anchor+(wanted-anchor)*Math.Max(0,t-.05);
    }
    /// <summary>渲染用快照：客机用主机下发的，主机 / 单机用本地模拟结果。</summary>
    private CombatSnapshot? RenderSnapshot(bool paused)
    {
        var snap=NetSession.RenderSnapshot()??combat?.Snapshot();
        if(snap is null)return null;
        // 客机：购买页写进渲染快照，界面仍由 GameDrawing 的购买菜单统一绘制
        if(NetSession.IsClient)snap=snap with{Menu=BuyMenu.Page};
        return snap with{Paused=paused};
    }
    /// <summary>HUD 右侧的联机状态。</summary>
    private static string LanLabel()
    {
        if(NetSession.IsHost)return "LAN HOST  players="+NetSession.HostPlayerCount+"  spectator="+NetSession.HostWatcherCount;
        if(NetSession.Watching)return "LAN SPECTATOR";
        return "LAN CLIENT"+(NetSession.AssignedBot>0?"  bot "+NetSession.AssignedBot:"");
    }
    private static void Sample(List<double> values,double value){if(values.Count>=8192)values.RemoveRange(0,4096);values.Add(value);}
    private static double P95(List<double> values)=>values.Count==0?0:values.OrderBy(x=>x).ElementAt((int)((values.Count-1)*.95));
    private static double Mean(List<double> values)=>values.Count==0?0:values.Average();
    private static double Max(List<double> values)=>values.Count==0?0:values.Max();
    private static Task WriteLater(string path,string text)=>BestEffort.WriteLater(path,text);
    private void ReportInput(bool final)
        =>BestEffort.Run(()=>CaptureInputReport(final));
    private void CaptureInputReport(bool final)
    {
        if(input is null||player is null)return;
        if(!final&&reportTask is {IsCompleted:false})return;
        string path=Path.Combine(DirectoryPath,"input-state.json");
        // Capture values on the UI thread; sorting metrics and JSON serialization run in the writer.
        var ui=uiCosts.ToArray();var builds=buildCosts.ToArray();var presents=presentCosts.ToArray();var intervals=inputIntervals.ToArray();var frameAges=ages.ToArray();
        var state=new{
            captured=input.Captured,reason=input.ReleaseReason,eye=player.Eye,yaw=player.Yaw,pitch=player.Pitch,
            distanceMoved=player.DistanceMoved,blockedSteps=player.BlockedSteps,input.MovementPresses,input.MouseSamples,
            input.EscapeCount,input.CaptureCount,input.MouseDistance,frames,seconds=clock.Elapsed.TotalSeconds,
            coalesced=worker?.Coalesced,completed=worker?.Completed,
            weapon=combat?.Weapon.Id,ammo=combat?.Ammo,reserve=combat?.Reserve,money=combat?.Money,health=combat?.Health,armor=combat?.Armor,kills=combat?.Kills,shots=combat?.Shots,hits=combat?.Hits,buyMenu=combat?.Menu,
            difficulty=combat?.Difficulty,round=combat?.RoundNumber,fov=combat?.Fov,drops=combat?.Drops.Count,spectator=combat is {Dead:true}?combat.Observer.Mode.ToString():"alive",
            player.Grounded,player.Crouched,player.JumpCount,player.CrouchCount,player.Speed,player.VerticalSpeed,input.ScorePresses
            ,inputStats=input.InputStats()
        };
        var previous=reportTask;
        reportTask=Task.Run(async()=>
        {
            if(previous is not null)try{await previous;}catch(System.Exception){} // A failed older report cannot poison later writes.
            BestEffort.Run(()=>
            {
            double Percentile(double[] values){Array.Sort(values);return values.Length==0?0:values[(int)((values.Length-1)*.95)];}
            string text=JsonSerializer.Serialize(new{
                state.captured,state.reason,state.eye,state.yaw,state.pitch,state.distanceMoved,state.blockedSteps,
                state.MovementPresses,state.MouseSamples,state.EscapeCount,state.CaptureCount,state.MouseDistance,state.frames,state.seconds,
                uiP95Ms=Percentile(ui),prepareP95Ms=Percentile(builds),presentP95Ms=Percentile(presents),inputIntervalP95Ms=Percentile(intervals),
                frameAgeP95Ms=Percentile(frameAges),state.coalesced,state.completed,state.weapon,state.ammo,state.reserve,state.money,state.health,state.armor,state.kills,state.shots,state.hits,state.buyMenu,
                state.difficulty,state.round,state.fov,state.drops,state.spectator,
                state.Grounded,state.Crouched,state.JumpCount,state.CrouchCount,state.Speed,state.VerticalSpeed,state.ScorePresses
                ,state.inputStats
            },new JsonSerializerOptions{WriteIndented=true});
            BestEffort.WriteText(path,text);
            });
        });
    }
    private void Save(string status)
        =>BestEffort.Run(()=>CaptureResults(status));
    private void CaptureResults(string status)
    {
        diagnostics.Save(DirectoryPath);
        string text=JsonSerializer.Serialize(new{
            status,seconds=clock.Elapsed.TotalSeconds,frames,activeSeconds=activeWallSeconds,activeUpdatesPerSecond=frames/Math.Max(.001,activeWallSeconds),
            worldDrawCalls=painter.DrawCalls,sourceFaces=scene.FaceCount,sourceMarks=scene.DrawingMarkCount,peakVisiblePolygons=peak,
            meanUiMs=Mean(uiCosts),p95UiMs=P95(uiCosts),maxUiMs=Max(uiCosts),meanPrepareMs=Mean(buildCosts),p95PrepareMs=P95(buildCosts),maxPrepareMs=Max(buildCosts),
            p95PresentMs=P95(presentCosts),p95InputIntervalMs=P95(inputIntervals),maxInputIntervalMs=Max(inputIntervals),p95FrameAgeMs=P95(ages),
            coalescedRequests=worker?.Coalesced,completedFrames=worker?.Completed,
            gcCollections=new[]{GC.CollectionCount(0)-initialGc[0],GC.CollectionCount(1)-initialGc[1],GC.CollectionCount(2)-initialGc[2]},
            note="UI callback/submission timings, not presented FPS. One background calculation, latest pending camera, one completed frame. Native CAD calls remain on UI thread."
        },new JsonSerializerOptions{WriteIndented=true});
        WriteLater(Path.Combine(DirectoryPath,"dust-async-results.json"),text);
    }
    public void Dispose()
    {
        if(disposed)return;disposed=true;
        bool activeDocument=false;
        var failures=BestEffort.Run(
            ()=>pulse?.Dispose(),()=>input?.Dispose(),()=>timer.Stop(),()=>timer.Dispose(),()=>clock.Stop(),()=>worker?.Dispose(),
            ()=>Acad.DocumentManager.DocumentToBeDestroyed-=OnDocumentClosing,
            ()=>Acad.EnterModal-=OnModal,()=>Acad.LeaveModal-=OnLeaveModal,()=>Acad.BeginQuit-=OnQuit,
            ()=>{if(added){if(!TransientManager.CurrentTransientManager.EraseTransient(anchor,viewports))throw new InvalidOperationException("AutoCAD could not remove the transient drawable");added=false;}},
            ()=>{if(registered){Overrule.RemoveOverrule(RXObject.GetClass(typeof(Polyline)),painter);registered=false;}},
            // Do not free objects still referenced by a failed native removal.
            ()=>{if(!added&&!registered)painter.Clear();},
            ()=>{if(!added&&!registered)painter.Dispose();},
            ()=>{if(!added&&!registered)anchor.Dispose();},
            ()=>{if(!savedOverruling)Overrule.Overruling=false;},
            ()=>activeDocument=Acad.DocumentManager.MdiActiveDocument==doc,
            ()=>{if(activeDocument)doc.Editor.SetCurrentView(savedView);},
            ()=>{if(activeDocument)Acad.SetSystemVariable("GRIDMODE",savedGrid);},
            ()=>{if(activeDocument)Acad.SetSystemVariable("UCSICON",savedUcs);},
            ()=>Acad.SetSystemVariable("CURSORTYPE",savedCursorType),()=>Acad.SetSystemVariable("PICKBOX",savedPickbox),
            ()=>Acad.SetSystemVariable("CURSORSIZE",savedCursor),()=>Acad.SetSystemVariable("LWDISPLAY",savedLineweight),
            ()=>{if(activeDocument)doc.Editor.UpdateScreen();},()=>savedView.Dispose());
        if(added||registered)retainedDrawables.Add((anchor,painter));
        // All optional reports run only after restoration has been attempted.
        BestEffort.Run(()=>ReportInput(true),()=>{if(!finished)Save("stopped");},
            ()=>{if(failures.Length>0)WriteLater(Path.Combine(DirectoryPath,"cleanup.error.txt"),string.Join("\n",failures.Select(e=>e.ToString())));});
    }
}
