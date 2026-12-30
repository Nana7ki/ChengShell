using System.Text.Json;
using Xunit;

namespace ChengShell.Core.Tests;

public class ColorTests
{
    [Theory]
    [InlineData(255,255,255)]
    [InlineData(0,0,0)]
    [InlineData(128,128,128)]
    [InlineData(255,0,0)]
    [InlineData(0,0,255)]
    [InlineData(0,255,0)]
    [InlineData(82,157,231)]
    [InlineData(121,75,229)]
    public void RepairAndRoundTrip(byte r,byte g,byte b)
    {
        var seed=new Rgb(r,g,b);
        var (l,c,h)=seed.Lch();
        Assert.Equal(seed,Rgb.FromLch(l,c,h));
        foreach(bool dark in new[]{true,false})
        foreach(double a in new[]{0,.4,.6,.85,1})
        {
            var (surface,text,alpha)=Palette.Repair(seed,dark,a);
            Assert.InRange(alpha,a,1);
            foreach(Rgb under in new Rgb[]{new(255,255,255),new(0,0,0),seed})
            {
                var bg=surface.Mix(under,1-alpha);
                Assert.True(bg.Contrast(text)>=7);
                Assert.True(bg.Mix(dark?new(255,255,255):default,.20).Contrast(text)>=7);
            }
        }
    }
    [Fact] public void ContrastIsWcag()
    {
        Rgb white=new(255,255,255);
        Assert.Equal(21,white.Contrast(default),8);
        Assert.Equal(1,white.Contrast(white));
        Assert.Equal(4.478,white.Contrast(new(119,119,119)),3);
    }
    [Fact] public void DominantRedBeatsWhite()
    {
        Rgb red=new(250,22,19);
        Assert.Equal(red,Palette.Extract([new(255,255,255),red,red]));
    }
    [Fact] public void TokensRemainSafeWithWarmth()
    {
        static Rgb Parse(string h)=>new(Convert.ToByte(h[1..3],16),Convert.ToByte(h[3..5],16),Convert.ToByte(h[5..],16));
        foreach(bool dark in new[]{true,false})
        foreach(int warmth in new[]{0,30,100})
        foreach(int opacity in new[]{40,80,100})
        {
            var p=Palette.Create(new(88,47,196),new(){ Dark=dark,Warmth=warmth,Opacity=opacity });
            Assert.True(Parse(p.Base).Mix(dark?new(255,255,255):default,1-p.Opacity).Contrast(Parse(p.Text))>=7);
        }
    }
}

public class NotificationPolicyTests
{
    [Theory]
    [InlineData(false,false,false,AlertPolicy.Allow,true,true)]
    [InlineData(true,false,false,AlertPolicy.PriorityOnly,false,true)]
    [InlineData(true,true,false,AlertPolicy.DoNotDisturb,false,false)]
    [InlineData(false,false,true,AlertPolicy.Silent,false,false)]
    [InlineData(true,true,true,AlertPolicy.Silent,false,false)]
    public void ManualPreferencesOverrideFocus(bool focus,bool dnd,bool silent,AlertPolicy expected,bool normal,bool urgent)
    {
        var config=new Settings {DoNotDisturb=dnd,Silent=silent?[Source.Codex]:[]};
        var rule=NotificationPolicy.For(config,Source.Codex,focus);
        Assert.Equal(expected,rule);
        Assert.Equal(normal,NotificationPolicy.Reveal(rule,0));
        Assert.Equal(urgent,NotificationPolicy.Reveal(rule,2));
    }

    [Fact] public void LegacyMuteStaysBlockedAndMigrationIsIdempotent()
    {
        var config=new Settings {Muted=[Source.QQ],Silent=[Source.Weixin]}.Normalize().Normalize();
        Assert.Empty(config.Muted);
        Assert.Equal(Source.QQ,Assert.Single(config.Blocked));
        Assert.Equal(AlertPolicy.Blocked,NotificationPolicy.For(config,Source.QQ,true));
        Assert.Equal(AlertPolicy.Silent,NotificationPolicy.For(config,Source.Weixin,true));
    }
    [Fact] public void ReadCompletionCannotClearNewArrivals()
    {
        var box=new Inbox();
        var notice=new Notice(Source.Codex,Channel.Session,"标题","正文");
        box.Push(notice,1);
        var captured=box.UnreadFor(Source.Codex);
        box.Push(notice with {Body="确认",Priority=2},2);
        box.ReadActivated(captured);
        Assert.Equal("确认",Assert.Single(box.Items).Body);
    }
    [Fact] public void WindowReadRespectsLateTargetsAndUnboundMessages()
    {
        var box=new Inbox();
        box.Push(new(Source.Codex,Channel.Toast,"A","待确认"),1);
        var first=Assert.Single(box.Keys);
        box.Push(new(Source.Codex,Channel.Flash,"","",12),2);
        box.Push(new(Source.Codex,Channel.Flash,"B","",23),3);
        box.Push(new(Source.Codex,Channel.Toast,"C","未绑定"),2000);
        Assert.Equal(first,Assert.Single(box.UnreadForWindow(Source.Codex,12,false)));
        box.ReadActivated(box.UnreadForWindow(Source.Codex,12,false));
        Assert.Empty(box.UnreadForWindow(Source.Codex,12,false));
        Assert.Single(box.UnreadForWindow(Source.Codex,12,true));
        Assert.Equal(2,box.UnreadForWindow(Source.Codex,23,true).Length);
    }

    [Fact] public void ExactDelayedSummaryDoesNotPopTwice()
    {
        var box=new Inbox();
        Assert.True(box.Push(new(Source.Codex,Channel.Toast,"完成","同一摘要"),100));
        Assert.False(box.Push(new Notice(Source.Codex,Channel.Session,"完成","同一摘要")
            {ObservedAt=110,Session=Guid.NewGuid()},5110));
        Assert.Single(box.Items);
    }

    [Fact] public void DelayedSessionCanMatchExactToastByObservationTime()
    {
        var box=new Inbox();
        box.Push(new(Source.Codex,Channel.Toast,"标题","正文"),100);
        box.Push(new Notice(Source.Codex,Channel.Session,"确认","正文",0,2) {ObservedAt=130,Session=Guid.NewGuid()},5130);
        Assert.Equal(2,Assert.Single(box.Items).Priority);
    }
    [Fact] public void LastQuotaConsumerCancelsInflightWorkAndReenableGetsFreshToken()
    {
        var quota=new Plugin("quota-widget","测试",1,["quota"]){Mode="custom_html"};
        var metrics=quota with {Permissions=["metrics"]};
        using var cycle=new QuotaSubscription();
        Assert.False(cycle.Update(false,[quota]));
        Assert.False(cycle.Update(true,[metrics]));
        Assert.True(cycle.Update(true,[quota,metrics]));
        var first=cycle.Token!.Value;
        bool cancelled=false;
        using var registration=first.Register(()=>cancelled=true);
        Assert.False(cycle.Update(true,[quota]));
        Assert.False(cancelled);
        Assert.True(cycle.Update(true,[metrics]));
        Assert.True(cancelled);
        Assert.Null(cycle.Token);
        Assert.True(cycle.Update(true,[quota]));
        Assert.NotEqual(first,cycle.Token);
        Assert.False(cycle.Token!.Value.IsCancellationRequested);
        Assert.True(cycle.Update(false,[quota]));
    }

    [Fact] public void SliderClampPreservesPathListsWithoutCheckingDisk()
    {
        var config=new Settings {Pins=["missing.exe"],Folders=["missing"],Opacity=1};
        var next=config.ClampValues();
        Assert.Same(config.Pins,next.Pins);
        Assert.Same(config.Folders,next.Folders);
        Assert.Equal(40,next.Opacity);
    }
}

public class WatchdogAckTests
{
    static readonly WatchdogCommand takeover=new(true,true,true,true,83,40);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EverySplitRetainsSuffixAndHeartbeatsOnlyCountWholeFrames(bool ack)
    {
        var first=new WatchdogFrame(3,takeover);
        var next=new WatchdogFrame(4,default);
        byte[] bytes=[..first.Encode(ack),..next.Encode(ack)];
        for(int n=1;n<bytes.Length;n++)
        {
            int used=WatchdogFrame.Consume(bytes.AsSpan(0,n),out var decoded,ack);
            Assert.Equal(n<WatchdogFrame.Size?0:WatchdogFrame.Size,used);
            Assert.Equal(n<WatchdogFrame.Size?default:first,decoded);
            Assert.Equal(bytes.Length-used,WatchdogFrame.Consume(bytes.AsSpan(used),out decoded,ack));
            Assert.Equal(next,decoded);
        }
    }

    [Fact] public void WrongDirectionMalformedAndBackwardsFramesAreRejected()
    {
        var v=new WatchdogFrame(2,takeover);
        Assert.Throws<InvalidDataException>(()=>WatchdogFrame.Consume(v.Encode(),out _,true));
        Assert.Throws<InvalidDataException>(()=>WatchdogFrame.Consume(v.Encode(true),out _));
        var bytes=v.Encode();
        bytes[1]=0x70;
        Assert.Throws<InvalidDataException>(()=>WatchdogFrame.Consume(bytes,out _));
        Assert.Throws<InvalidDataException>(()=>WatchdogFrame.Consume([..v.Encode(),..new WatchdogFrame(1,default).Encode()],out _));
        Assert.Throws<InvalidDataException>(()=>WatchdogFrame.Consume([..v.Encode(),..new WatchdogFrame(2,default).Encode()],out _));
        Assert.Throws<InvalidDataException>(()=>new WatchdogFrame(0,default).Encode());
    }

    [Fact] public void ValidBatchTailCannotHideAReplayAcrossReads()
    {
        var prior=new WatchdogFrame(4,takeover);
        var replay=new WatchdogFrame(3,default);
        var valid=new WatchdogFrame(5,default);
        Assert.Throws<InvalidDataException>(()=>WatchdogFrame.Consume([..replay.Encode(),..valid.Encode()],out _,previous:prior));
        Assert.Equal(0,WatchdogFrame.Consume(valid.Encode().AsSpan(0,3),out var retained,previous:prior));
        Assert.Equal(prior,retained);
    }

    [Fact] public void CrashDuringReleaseRetainsBothDutiesUntilApplied()
    {
        var ledger=new RecoveryLedger();
        var active=ledger.Prepare(takeover);
        Assert.True(ledger.Trays && ledger.Icons);
        Assert.True(ledger.Confirm(active));
        var release=ledger.Prepare(default);
        Assert.Equal(release,ledger.Prepare(default));
        Assert.False(ledger.Confirm(active));
        Assert.False(ledger.Confirm(release with {Command=takeover}));
        Assert.True(ledger.Trays && ledger.Icons);
        Assert.True(ledger.Confirm(release));
        Assert.False(ledger.Trays || ledger.Icons);
    }

    [Fact] public void StaleReleaseCannotDisarmNewTakeover()
    {
        var ledger=new RecoveryLedger();
        ledger.Prepare(takeover);
        var release=ledger.Prepare(default);
        var icons=ledger.Prepare(takeover with {Replace=false});
        Assert.False(ledger.Confirm(release));
        Assert.True(ledger.Trays && ledger.Icons);
        Assert.True(ledger.Confirm(icons));
        Assert.False(ledger.Trays);
        Assert.True(ledger.Icons);
        ledger.Prepare(takeover);
        Assert.False(ledger.Confirm(icons));
        Assert.True(ledger.Trays && ledger.Icons);
    }

    [Fact] public async Task SplitAckOnRealDuplexPipeCannotReleaseBeforeLastByte()
    {
        var id=WatchdogFrame.Prefix+Guid.NewGuid().ToString("N");
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var ct=timeout.Token;
        using var host=new System.IO.Pipes.NamedPipeServerStream(id,System.IO.Pipes.PipeDirection.InOut,1,
            System.IO.Pipes.PipeTransmissionMode.Byte,System.IO.Pipes.PipeOptions.Asynchronous|System.IO.Pipes.PipeOptions.CurrentUserOnly,
            WatchdogFrame.BufferSize,WatchdogFrame.BufferSize);
        using var peer=new System.IO.Pipes.NamedPipeClientStream(".",id,System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous);
        await Task.WhenAll(host.WaitForConnectionAsync(ct),peer.ConnectAsync(ct));
        var ledger=new RecoveryLedger();
        ledger.Prepare(takeover);
        var release=ledger.Prepare(default);
        var packet=new byte[WatchdogFrame.Size];
        await host.WriteAsync(release.Encode(),ct);
        await peer.ReadExactlyAsync(packet,ct);
        Assert.Equal(packet.Length,WatchdogFrame.Consume(packet,out var request));
        var ack=request.Encode(ack:true);
        var receipt=host.ReadExactlyAsync(packet,ct).AsTask();
        await peer.WriteAsync(ack.AsMemory(0,ack.Length-1),ct);
        Assert.False(receipt.IsCompleted);
        Assert.True(ledger.Trays && ledger.Icons);
        await peer.WriteAsync(ack.AsMemory(ack.Length-1),ct);
        await receipt;
        Assert.Equal(packet.Length,WatchdogFrame.Consume(packet,out var applied,ack:true));
        Assert.True(ledger.Confirm(applied));
        Assert.False(ledger.Trays || ledger.Icons);
    }

    [Fact] public void ShutdownNeverDisarmsFallbackAndIsTerminal()
    {
        var ledger=new RecoveryLedger();
        ledger.Prepare(takeover);
        var shutdown=ledger.Prepare(default(WatchdogCommand) with {Shutdown=true});
        Assert.Equal(WatchdogFrame.Size,WatchdogFrame.Consume([..shutdown.Encode(),1,2],out var decoded));
        Assert.Equal(shutdown,decoded);
        Assert.False(ledger.Confirm(shutdown));
        Assert.True(ledger.Trays && ledger.Icons);
    }
}

public class NoticeTests
{
    [Theory]
    [InlineData("WeChat",Source.Weixin)]
    [InlineData("weixin.EXE",Source.Weixin)]
    [InlineData(@"Program Files\Weixin\Weixin.exe",Source.Weixin)]
    [InlineData("微信",Source.Weixin)]
    [InlineData("QQEX",Source.QQ)]
    [InlineData("qq.exe",Source.QQ)]
    [InlineData(@"QQ\QQ.exe",Source.QQ)]
    [InlineData("electron.app.Antigravity",Source.Antigravity)]
    [InlineData("Antigravity.exe",Source.Antigravity)]
    [InlineData("OpenAI.Codex_abc123!App",Source.Codex)]
    [InlineData("OpenAI.Codex_abc",Source.Codex)]
    [InlineData("codex",Source.Codex)]
    [InlineData("QQ",Source.QQ)]
    [InlineData("Weixin",Source.Weixin)]
    [InlineData("OpenAI.Codex_2p2nqsd0c76g0!App",Source.Codex)]
    [InlineData("OpenAI.Codex_2p2nqsd0c76g0!Skydive",null)]
    [InlineData("OpenAI.Codex_2p2nqsd0c76g0!CodexChromeNativeHost",null)]
    [InlineData("OpenAI.Codex_2p2nqsd0c76g0!CodexCoreCommandRunner",null)]
    [InlineData("QQExtension_xxx!Menu",null)]
    [InlineData("WeixinShare_xxx!WeixinShare",null)]
    [InlineData("QQMusic",null)]
    [InlineData("OpenAI.CodexEvil",null)]
    [InlineData("NotWeChat",null)]
    [InlineData(null,null)]
    public void Identity(string? id,Source? expected)=>Assert.Equal(expected,Notice.Identify(id?.Contains('\\')==true ? Path.GetFullPath(id) : id));

    readonly Notice flash=new(Source.QQ,Channel.Flash,"new","",12);
    readonly Notice toast=new(Source.QQ,Channel.Toast,"a","b");
    readonly Inbox box=new();
    [Fact] public void UpgradeRetainsTarget()
    {
        Assert.True(box.Push(flash,1));
        Assert.True(box.Push(toast,200));
        Assert.Equal(toast with {Window=12},Assert.Single(box.Items));
    }
    [Fact] public void ReverseOrderKeepsDetail()
    {
        Assert.True(box.Push(toast,1));
        Assert.False(box.Push(flash,500));
        Assert.Equal(toast,Assert.Single(box.Items));
        Assert.Equal(flash.Window,box.TargetAt(0));
    }
    [Fact] public void LateFlashFollowsToastThroughReordering()
    {
        box.Push(toast,1);
        Assert.False(box.Push(flash,500));
        box.Push(toast with {Source=Source.Codex,Priority=1,Window=88},520);
        Assert.Equal(88,box.TargetAt(0));
        Assert.Equal(12,box.TargetAt(1));
        box.Dismiss(0);
        Assert.Equal(12,box.TargetAt(0));
        Assert.Equal(0,box.TargetAt(1));
        Assert.Equal(0,box.TargetAt(-1));
    }
    [Fact] public void DedupExpires()
    {
        Assert.True(box.Push(toast,0));
        Assert.False(box.Push(toast,2499));
        Assert.True(box.Push(toast,2500));
        Assert.Equal(2,box.Items.Length);
    }
    [Fact] public void PriorityAndRead()
    {
        box.Push(toast,0);
        var error=toast with {Source=Source.Codex,Priority=2};
        box.Push(error,10);
        Assert.Equal(error,box.Items[0]);
        box.Read(Source.QQ);
        Assert.Equal(error,Assert.Single(box.Items));
        box.Dismiss(0);
        Assert.Empty(box.Items);
    }
    [Fact] public void MuteAllowsExplicitDemo()
    {
        box.Muted.Add(Source.QQ);
        Assert.False(box.Push(flash,1));
        Assert.True(box.Push(flash with {Channel=Channel.Test},2));
    }
    [Fact] public void Bounded()
    {
        for(int i=0;i<60;i++) box.Push(toast with {Title=i.ToString()},i);
        Assert.Equal(32,box.Items.Length);
        Assert.Equal("0",box.Items[0].Title);
    }
    [Fact] public void ClickTracksMergedNoticeThroughReorderAndRejectsRemovedKey()
    {
        box.Push(flash,0);
        long selected=box.UpdatedKey;
        box.Push(toast,200);
        Assert.Equal(selected,box.UpdatedKey);
        box.Push(toast with {Source=Source.Codex,Priority=2},212);
        Assert.Equal(1,box.IndexOf(selected));
        Assert.Equal(12,box.TargetAt(box.IndexOf(selected)));
        box.Dismiss(box.IndexOf(selected));
        box.Push(toast,4000);
        Assert.Equal(-1,box.IndexOf(selected));
        Assert.DoesNotContain(selected,box.Keys);
        Assert.Equal(2,box.Items.Length);
    }
    [Fact] public void OverflowDoesNotConsumeDedupWindow()
    {
        for(int i=0;i<32;i++) Assert.True(box.Push(toast with {Title=i.ToString()},i));
        Assert.False(box.Push(toast,40));
        box.Dismiss(0);
        Assert.True(box.Push(toast,41));
        Assert.False(box.Push(toast,42));
    }
    [Fact] public void OverflowCannotRevealAnUnrelatedNotice()
    {
        for(int i=0;i<32;i++) Assert.True(box.Push(toast with {Title=i.ToString()},i));
        Assert.False(box.Push(toast with {Title="queue full"},32));
        Assert.True(box.Push(toast with {Source=Source.Codex,Priority=2},33));
        Assert.Equal(32,box.Items.Length);
        Assert.Equal(Source.Codex,box.Items[0].Source);
    }
}

public class InputTests
{
    [Theory]
    [InlineData("1+2*3","7")]
    [InlineData("1.1+2.2","3.3")]
    [InlineData(" ( 1 + 2 ) × 3 ","9")]
    [InlineData("10%4","2")]
    [InlineData("1--4","5")]
    [InlineData("-(4+1)÷2","-2.5")]
    [InlineData("9/3/3","1")]
    [InlineData("-.5*4","-2")]
    [InlineData("1/0",null)]
    [InlineData("2;shutdown",null)]
    [InlineData("1 2",null)]
    [InlineData("1e3",null)]
    [InlineData("2(+1)",null)]
    [InlineData("1+()",null)]
    [InlineData("2..3",null)]
    [InlineData("",null)]
    [InlineData("1\0+2",null)]
    [InlineData("79228162514264337593543950335+1",null)]
    public void Calculator(string input,string? expected)=>Assert.Equal(expected,Arithmetic.Try(input));
    [Fact] public void ExpressionBound()=>Assert.Null(Arithmetic.Try(new string('-',200)+"1"));

    [Theory]
    [InlineData("微信","wx",700)]
    [InlineData("文件资源管理器","wjzy",700)]
    [InlineData("QQ音乐","qqyy",700)]
    [InlineData("快乐","kl",700)]
    [InlineData("银行","yh",700)]
    [InlineData("行走","xz",700)]
    [InlineData("Codex","codex",1000)]
    [InlineData("Antigravity","Ant",800)]
    [InlineData("Antigravity","gravity",600)]
    [InlineData("微信","qq",0)]
    public void Match(string name,string q,int expected)=>Assert.Equal(expected,new SearchKey(name).Score(q));
    [Fact] public void FuzzyPreservesOrder()
    {
        var item=new SearchKey("Visual Studio Code");
        Assert.InRange(item.Score("vsc"),1,499);
        Assert.Equal(0,item.Score("csv"));
    }
    [Theory]
    [InlineData(2024,2,10,"正月初一")]
    [InlineData(2025,1,29,"正月初一")]
    [InlineData(2024,9,17,"八月十五")]
    public void Lunar(int y,int m,int d,string lunar)=>Assert.Equal(lunar,CalendarInfo.Read(new(y,m,d)).Lunar);
    [Theory]
    [InlineData(2024,4,4,"清明")]
    [InlineData(2024,6,21,"夏至")]
    [InlineData(2024,12,21,"冬至")]
    public void Solar(int y,int m,int d,string term)=>Assert.Equal(term,CalendarInfo.Read(new(y,m,d)).Term);
}

public class BoundaryTests
{
    const string Good="""{"id":"demo","name":"日历","version":1,"permissions":["calendar"],"widget":{"kind":"calendar","x":0,"y":0,"width":300,"height":160}}""";
    [Fact] public void ValidManifest()=>Assert.Equal("calendar",Plugin.Parse(Good,"demo").Widget!.Kind);
    [Theory]
    [InlineData("demo","../outside")]
    [InlineData("demo","Demo")]
    [InlineData("demo","other")]
    [InlineData("300","2000")]
    [InlineData("[\"calendar\"]","[]")]
    [InlineData("calendar","exec")]
    [InlineData("160","0")]
    [InlineData(":1,",":2,")]
    public void Denied(string from,string to)=>Assert.Throws<InvalidDataException>(()=>Plugin.Parse(Good.Replace(from,to),"demo"));
    [Fact] public void ProhibitScripts()=>Assert.Throws<JsonException>(()=>Plugin.Parse(Good.Insert(1,"\"script\":\"x\", "),"demo"));
    [Fact] public void DenyExternalAction()=>Assert.Throws<InvalidDataException>(()=>Plugin.Parse(
        """{"id":"demo","name":"x","version":1,"permissions":["commands"],"commands":[{"label":"hi","action":"cmd.exe"}]}""","demo"));
    [Fact] public void RejectNullManifest()=>Assert.Throws<InvalidDataException>(()=>Plugin.Parse("null","demo"));
    [Fact] public void Clamp()
    {
        var s=new Settings {Zoom=double.PositiveInfinity,Size=80,Opacity=0,Pins=["file.cmd","explorer.exe","explorer.exe"]}.Normalize();
        Assert.Equal(1.55,s.Zoom);
        Assert.Equal(64,s.Size);
        Assert.Equal(40,s.Opacity);
        Assert.Equal("explorer.exe",Assert.Single(s.Pins));
    }
    [Fact] public void QuickLinksAreLocalDirectories()
    {
        string dir=AppContext.BaseDirectory;
        var config=new Settings { Folders=[dir,dir,"..","shell:AppsFolder",typeof(Store).Assembly.Location] };
        Assert.Equal(dir,Assert.Single(config.Normalize().Folders));
    }
    [Fact] public void NestedScriptIsRejected()=>Assert.Throws<JsonException>(()=>Plugin.Parse(
        Good.Replace("\"x\":0","\"x\":0,\"script\":\"x\""),"demo"));
    [Fact] public void AtomicPersistence()
    {
        var dir=Directory.CreateTempSubdirectory("cs-test-");
        try
        {
            string path=Path.Combine(dir.FullName,"settings.json");
            var store=new Store(path);
            Assert.True(store.Load().Dark);
            store.Save(new(){Size=37});
            store.Save(new(){Size=51,Dark=false});
            Assert.Equal(51,store.Load().Size);
            Assert.False(store.Load().Dark);
            File.WriteAllText(path,"{");
            Assert.Equal(37,store.Load().Size);
            Parallel.For(0,12,i=>store.Save(new(){Size=32+i}));
            Assert.InRange(store.Load().Size,32,43);
            Assert.Equal(2,dir.GetFiles().Length);
        }
        finally {dir.Delete(true);}
    }
    [Theory]
    [InlineData(1,false,false,true,LineState.OwnerExit)]
    [InlineData(1,true,true,true,LineState.RestoreRequested)]
    [InlineData(1,true,false,false,LineState.Disconnected)]
    [InlineData(649,true,false,true,LineState.Starting)]
    [InlineData(650,true,false,true,LineState.HeartbeatLost)]
    public void RecoveryBoundary(long tick,bool alive,bool hotkey,bool pipe,LineState expected)
    {
        var guard=new Recovery(0);
        Assert.Equal(expected,guard.Step(tick,alive,false,hotkey,pipe));
        if(guard.Tripped) Assert.Equal(expected,guard.Step(tick+1,true,true));
    }
    [Fact] public void HeartbeatExtendsDeadline()
    {
        var guard=new Recovery(0);
        Assert.Equal(LineState.Healthy,guard.Step(600,true,true));
        Assert.Equal(LineState.Healthy,guard.Step(1200,true));
        Assert.Equal(LineState.HeartbeatLost,guard.Step(1250,true,true));
        Assert.True(Recovery.DeadlineMs<1000);
    }
}

public class PhaseThreeTests
{
    static void Defaults(Settings value)
    {
        Assert.Equal(3,value.SchemaVersion);
        Assert.True(value.AutoHide);
        Assert.True(value.Floating);
        Assert.True(value.HideDesktopIcons);
        Assert.True(value.SuppressNativeToasts);
        Assert.False(value.ReserveTopBar);
        Assert.False(value.WidgetsLocked);
    }

    [Fact] public void DefaultExperience()=>Defaults(new());

    [Theory]
    [InlineData(null)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void OnlyMigrateOlderSettings(int? version)
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var path=Path.Combine(dir.FullName,"settings.json");
            var prefix=version==null ? "" : $"\"schemaVersion\":{version},";
            File.WriteAllText(path,"{"+prefix+"""
                "floating":false,"autoHide":false,"reserveTopBar":true,"hideDesktopIcons":false,
                "suppressNativeToasts":false,"widgetsLocked":true,"dark":false,"replace":false,
                "plugins":false,"pins":[],"positions":{"time":{"x":11,"y":25}}}
                """);
            var value=new Store(path).Load();
            Assert.False(value.Dark);
            Assert.False(value.Replace);
            Assert.False(value.Plugins);
            Assert.Empty(value.Pins);
            Assert.Equal(new Position(11,25),value.Positions["time"]);
            if(version is null or <3) Defaults(value);
            else
            {
                Assert.Equal(version.Value,value.SchemaVersion);
                Assert.False(value.Floating);
                Assert.False(value.AutoHide);
                Assert.False(value.HideDesktopIcons);
                Assert.False(value.SuppressNativeToasts);
                Assert.True(value.ReserveTopBar);
                Assert.True(value.WidgetsLocked);
            }
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public void AlignedFramesAndLegacyHeartbeats()
    {
        var cmd=new WatchdogCommand(true,false,true,true,0xA3,255);
        Assert.Equal(new byte[]{0xA3,13,0xA3,255},cmd.Encode());
        Assert.True(WatchdogCommand.TryDecode([0xA3,2,83,40,..cmd.Encode()],out var decoded));
        Assert.Equal(cmd,decoded);
        Assert.False(WatchdogCommand.TryDecode([0xA3,1,2],out _));
        Assert.False(WatchdogCommand.TryDecode([0xA3,0x70,1,2],out _));
        Assert.True(WatchdogCommand.TryDecode([..cmd.Encode(),0xA3,1],out var partial));
        Assert.Equal(cmd,partial);
        Assert.True(WatchdogCommand.TryDecode([..cmd.Encode(),255],out var stop) && stop.Shutdown);
        Assert.True(WatchdogCommand.TryDecode([255],out stop) && stop.Shutdown);
        Assert.True(WatchdogCommand.TryDecode([84],out var old));
        Assert.Equal(new WatchdogCommand(true,true,false,false,83,40),old);
        Assert.Equal(default,WatchdogCommand.FromLegacyByte(0));
        Assert.Equal(162,WatchdogCommand.FromLegacyByte(163).DockReserveDip);
        Assert.True(WatchdogCommand.TryDecode((cmd with {Shutdown=true}).Encode(),out stop) && stop.Shutdown);
    }

    [Fact]
    public void StreamPreservesCompleteCommandBeforeSplitFrame()
    {
        var first=new WatchdogCommand(true,false,true,true,0,0);
        var second=new WatchdogCommand(false,false,false,false,0xA3,255);
        byte[] stream=[..first.Encode(),..second.Encode()];
        for(int split=1;split<stream.Length;split++)
        {
            bool framed=false;
            int n=WatchdogCommand.Consume(stream.AsSpan(0,split),ref framed,out var current);
            Assert.Equal(split<4?0:4,n);
            Assert.Equal(split<4?default:first,current);
            Assert.Equal(split>=4,framed);
            Assert.Equal(stream.Length-n,WatchdogCommand.Consume(stream.AsSpan(n),ref framed,out current));
            Assert.Equal(second,current);
        }
    }

    [Fact]
    public void BadFrameCannotRearmOrExtendHeartbeat()
    {
        bool framed=false;
        var guard=new Recovery(0);
        Assert.Equal(4,WatchdogCommand.Consume([0xA3,0,0,0],ref framed,out _));
        int n=WatchdogCommand.Consume([0xA3,1,0],ref framed,out _);
        Assert.Equal(0,n);
        guard.Step(640,true,n>0);
        Assert.Equal(LineState.HeartbeatLost,guard.Step(650,true));
        Assert.Throws<InvalidDataException>(()=>WatchdogCommand.Consume([0xA3,0x70,1,2],ref framed,out _));
        Assert.Throws<InvalidDataException>(()=>WatchdogCommand.Consume([84],ref framed,out _));
    }

    [Fact]
    public void LegacyAndFramedShutdownAreTerminalWithinBatch()
    {
        bool framed=false;
        Assert.Equal(2,WatchdogCommand.Consume([163,84],ref framed,out var old));
        Assert.Equal(83,old.DockReserveDip);
        Assert.Equal(4,WatchdogCommand.Consume([0xA3,128,0,0,84],ref framed,out var stop));
        Assert.True(stop.Shutdown);
        Assert.Equal(1,WatchdogCommand.Consume([255,0xA3,1,0,0],ref framed,out stop));
        Assert.True(stop.Shutdown);
    }

    [Fact]
    public void AllowedPinSupportsStoreAppsAndBlocksInjection()
    {
        Assert.True(Settings.AllowedPin(@"shell:AppsFolder\OpenAI.Codex_2p2nqsd0c76g0!App"));
        Assert.True(Settings.AllowedPin(@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App"));
        Assert.False(Settings.AllowedPin(@"shell:AppsFolder\"));
        Assert.False(Settings.AllowedPin(@"shell:AppsFolder\..\cmd.exe"));
        Assert.False(Settings.AllowedPin(@"shell:AppsFolder\App & calc.exe"));
        Assert.False(Settings.AllowedPin(@"shell:AppsFolder\App"" --arg"));
    }
}
