using ChengShell.Native;
using Xunit;
using Xunit.Abstractions;

namespace ChengShell.Core.Tests;

public class SourceRoutingTests
{
    static AppWindow Window(long id,Source app=Source.QQ)=>new(id,"app","title","app.exe","",app,false,false)
        {ProcessId=10,Instance=id,Started=500};
    [Fact]
    public void HiddenHandlePrefersVisibleSiblingOrAsksForChoice()
    {
        var old=Window(20);
        var current=Window(21);
        var other=Window(22);
        var foreign=Window(20,Source.Weixin);
        Assert.Equal(current,SourceRouting.Choose([foreign,current],Source.QQ,20,old).Target);
        Assert.Equal(ActivationResult.Missing,SourceRouting.Choose([foreign],Source.QQ,20,old).Failure);
        Assert.Equal(ActivationResult.Ambiguous,SourceRouting.Choose([current,other],Source.QQ,20,old).Failure);
        Assert.Equal(old,SourceRouting.Choose([other,old],Source.QQ,20,old).Target);
        Assert.Equal(ActivationResult.Ambiguous,SourceRouting.Choose([old with {Instance=34},other],Source.QQ,20,old).Failure);
    }

    [Fact]
    public void ConfirmedReplacementOnlyClearsTheOriginalNotification()
    {
        var inbox=new Inbox();
        var old=Window(20);
        var current=Window(21);
        Assert.True(inbox.Push(new(Source.QQ,Channel.Toast,"one","a",20),10));
        var key=inbox.UpdatedKey;
        var bindings=new Dictionary<long,AppWindow>{{key,old}};
        Assert.True(inbox.Push(new(Source.QQ,Channel.Toast,"two","b",22),50));
        Assert.True(inbox.Push(new(Source.Weixin,Channel.Toast,"three","c",21),60));
        Assert.Empty(SourceRouting.Confirm(inbox,current,[key],true,[],bindings));
        Assert.Empty(SourceRouting.Confirm(inbox,current,[key],true,[current with {Instance=40}],bindings));
        Assert.Empty(SourceRouting.Confirm(inbox,current,[key],false,[current,Window(22)],bindings));
        Assert.Equal([key],SourceRouting.Confirm(inbox,current,[key],false,[current],bindings));
        var confirmed=SourceRouting.Confirm(inbox,current,[key],true,[current,Window(22)],bindings);
        Assert.Equal([key],confirmed);
        inbox.ReadActivated(confirmed);
        Assert.Equal(["two","three"],inbox.Items.Select(i=>i.Title));
        Assert.Empty(SourceRouting.Confirm(inbox,current,[key],true,[current],bindings));
    }

    [Fact]
    public async Task TrayWakeAfterWindowClosedAcknowledgesOnlyOnForegroundConfirmation()
    {
        var inbox=new Inbox();
        var old=Window(15);
        var active=Window(33);
        Assert.True(inbox.Push(new(Source.QQ,Channel.Toast,"QQ","旧消息",old.Id),80));
        var captured=inbox.UnreadFor(Source.QQ);
        var originals=new Dictionary<long,AppWindow>{{inbox.UpdatedKey,old}};
        Assert.Equal(ActivationResult.Missing,SourceRouting.Choose([],Source.QQ,old.Id,old).Failure);
        var result=await SourceRouting.Wake(()=>Task.FromResult(true),()=>throw new InvalidOperationException(),
            ()=>[],_=>throw new InvalidOperationException(),()=>{
                Assert.Single(inbox.Items);
                Assert.True(inbox.Push(new(Source.QQ,Channel.Toast,"QQ","新消息",active.Id),180));
                var keys=SourceRouting.Confirm(inbox,active,captured,true,[active],originals);
                inbox.ReadActivated(keys);
                return Task.FromResult(ActivationResult.Activated);
            });
        Assert.Equal(ActivationResult.Activated,result);
        Assert.Equal("新消息",Assert.Single(inbox.Items).Body);
    }

    [Theory]
    [InlineData(@"Apps\QQ.exe","QQ",Source.QQ)]
    [InlineData(@"Apps\WeChat.exe","微信",Source.Weixin)]
    [InlineData(@"shell:AppsFolder\Tencent.QQNT_abc!App","QQ",Source.QQ)]
    [InlineData(@"Apps\微信.lnk","微信",Source.Weixin)]
    [InlineData(@"Apps\QQMusic.exe","QQ音乐",null)]
    [InlineData(@"shell:AppsFolder\QQExtension_abc!App","QQ",null)]
    public void PinIdentity(string path,string label,Source? expected)=>
        Assert.Equal(expected,SourceRouting.IdentifyPin(path.StartsWith("shell:") ? path : Path.GetFullPath(path),label));

    [Theory]
    [InlineData(true,true,true,1,ActivationResult.Activated,"tray,confirm")]
    [InlineData(true,true,true,2,ActivationResult.Activated,"tray,confirm,running,run.exe,confirm")]
    [InlineData(false,true,true,1,ActivationResult.Activated,"tray,running,run.exe,confirm")]
    [InlineData(false,false,true,1,ActivationResult.Activated,"tray,running,app.lnk,confirm")]
    [InlineData(false,false,false,0,ActivationResult.Missing,"tray,running")]
    [InlineData(true,false,false,0,ActivationResult.ForegroundDenied,"tray,confirm,running")]
    [InlineData(false,true,true,0,ActivationResult.ForegroundDenied,"tray,running,run.exe,confirm,app.lnk,confirm")]
    public async Task WakeIsOrderedAndRequiresConfirmation(bool tray,bool running,bool installed,int success,
        ActivationResult result,string expected)
    {
        List<string> calls=[];
        int checks=0;
        var value=await SourceRouting.Wake(
            ()=>{calls.Add("tray");return Task.FromResult(tray);},
            ()=>{calls.Add("running");return Task.FromResult(running?"run.exe":null);},
            ()=>installed?["app.lnk","APP.lnk"]:[],
            path=>{calls.Add(path);return true;},
            ()=>{calls.Add("confirm");return Task.FromResult(++checks==success?ActivationResult.Activated:ActivationResult.Missing);});
        Assert.Equal(result,value);
        Assert.Equal(expected,string.Join(',',calls));
    }
    [Fact]
    public async Task FailedLaunchAndAmbiguousWakeNeverClaimActivation()
    {
        Assert.Equal(ActivationResult.Missing,await SourceRouting.Wake(()=>Task.FromResult(false),
            ()=>Task.FromResult<string?>(null),()=>["gone.exe"],_=>false,()=>throw new InvalidOperationException()));
        Assert.Equal(ActivationResult.Ambiguous,await SourceRouting.Wake(()=>Task.FromResult(true),
            ()=>throw new InvalidOperationException(),()=>[],_=>false,()=>Task.FromResult(ActivationResult.Ambiguous)));
    }
}

public class TrayTests(ITestOutputHelper log)
{
    [Theory]
    [InlineData(" QQ: 在线\r\n声音: 关闭\n 消息提示","QQ","在线",Source.QQ)]
    [InlineData(" 微信 ","微信","",Source.Weixin)]
    [InlineData("云盘示例 - 个人\r\n已备份和同步","云盘示例 - 个人","已备份和同步",null)]
    [InlineData("QQ音乐","QQ音乐","",null)]
    [InlineData("QQMusic","QQMusic","",null)]
    [InlineData("服务\n来自微信与 QQ","服务","来自微信与 QQ",null)]
    [InlineData("WeChat：有新消息","WeChat","有新消息",Source.Weixin)]
    public void CleansTooltipWithoutMatchingOtherProducts(string raw,string title,string status,Source? source)
    {
        var icon=Assert.IsType<TrayIcon>(Tray.Describe(raw,true,true,false));
        Assert.Equal(title,icon.Title);
        Assert.Equal(status,icon.Status);
        Assert.Equal(source,icon.Source);
        Assert.DoesNotContain('\r',icon.Tip);
        Assert.Contains(raw.Trim().Split('\n').Last().Trim(),icon.Tip);
    }
    [Fact]
    public void ArrowIsNotAnAppAndDuplicateRootsPreferActionableEntries()
    {
        Assert.True(Tray.IsArrow("SystemTrayIcon","显示隐藏的图标"));
        Assert.True(Tray.IsArrow("SystemTrayIcon"," Show hidden icons"));
        Assert.False(Tray.IsArrow("SystemTrayIcon","电池"));
        Assert.False(Tray.IsArrow("NotifyItemIcon","显示隐藏的图标"));
        Assert.Null(Tray.Describe(" \n ",false,true,false));
        var icon=Tray.Describe("QQ: A",false,false,false)!;
        Assert.Equal([2,3],Tray.Rank([icon,icon with {CanOpen=true,Hidden=true},
            icon with {CanOpen=true},Tray.Describe("QQ: B",true,true,false)!]));
    }

    [Fact]
    public async Task ReadOnlyNativeScan()
    {
        var roots=Tray.Roots().ToArray();
        var tray=new Tray();
        var snap=await Task.Run(tray.Scan);
        log.WriteLine($"roots={roots.Length} bridge={roots.Count(r=>Taskbar.ClassName(r.Handle).EndsWith("DesktopWindowContentBridge",StringComparison.Ordinal))} icons={snap.Items.Length} taskbar={snap.Items.Count(x=>!x.Hidden)} overflow={snap.Items.Count(x=>x.Hidden)} invokable={snap.Items.Count(x=>x.CanOpen)} QQ={snap.Items.Count(x=>x.Source==Source.QQ)} Weixin={snap.Items.Count(x=>x.Source==Source.Weixin)} expand={snap.CanExpand}");
        Assert.Equal(roots.Length,roots.Distinct().Count());
        Assert.Equal(snap.Items.Length,snap.Items.Select(x=>x.Key).Distinct().Count());
        Assert.Equal(snap.Items.Length,snap.Items.Select(x=>x.Tip).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(snap.Items,x=>Assert.False(string.IsNullOrWhiteSpace(x.Title)));
        var again=await Task.Run(tray.Scan);
        Assert.Empty(again.Items.Select(x=>x.Key).Intersect(snap.Items.Select(x=>x.Key)));
    }
}
