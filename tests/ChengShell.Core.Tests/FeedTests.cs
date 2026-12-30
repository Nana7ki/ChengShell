using System.Collections.Concurrent;
using System.Text;
using ChengShell.Native;
using Xunit;

namespace ChengShell.Core.Tests;

public class ToastTests
{
    static Notice? Read(string xml,string id="QQ")=>ToastXml.Parse(id,Encoding.UTF8.GetBytes(xml));
    static Notice Text(string nodes,string template="ToastGeneric")=>
        Read($"<toast><visual><binding template='{template}'>{nodes}</binding></visual></toast>")!;

    [Theory]
    [InlineData("ToastGeneric")]
    [InlineData("ToastText02")]
    [InlineData("ToastImageAndText02")]
    public void BindingShapes(string template)=>Assert.Equal(
        new Notice(Source.QQ,Channel.Toast,"新消息","你好"),Text("<text id='1'>新消息</text><text id='2'>你好</text>",template));

    [Fact]
    public void NestedGroupsEntitiesLineBreaksAndAttribution()
    {
        var notice=Text("""
            <text> 甲 &amp; 乙 </text><group><subgroup><text> 一&#13;&#10;二 </text>
            <text><![CDATA[<三>]]></text></subgroup></group><text placement="attribution">来源</text>
            """);
        Assert.Equal("甲 & 乙",notice.Title);
        Assert.Equal("一\n二\n<三>",notice.Body);
    }

    [Fact]
    public void NamespacedWithAlternativeBindingsUsesGenericOnce()
    {
        var notice=Read("""
          <toast xmlns="urn:demo"><visual>
            <binding template="ToastText01"><text>旧模板</text></binding>
            <binding template="ToastGeneric"><text>主标题</text><text>正文</text></binding>
          </visual><actions><text>动作</text></actions></toast>
          ""","Other");
        Assert.Equal(new Notice(Source.System,Channel.Toast,"主标题","正文"),notice);
    }

    [Fact]
    public void BlankTitleRetainsBody()=>Assert.Equal(new Notice(Source.QQ,Channel.Toast,"新通知","正文"),
        Text("<text> </text><text>正文</text>"));
    [Fact]
    public void SingleLineFallback()=>Assert.Equal("点击查看详情",Text("<text>通知</text><text/>").Body);

    [Fact]
    public void Utf16BomAndNullPadding()
    {
        byte[] data=[..Encoding.Unicode.GetPreamble(),..Encoding.Unicode.GetBytes(
            "<toast><visual><binding><text>你好</text></binding></visual></toast>\0")];
        Assert.Equal("你好",ToastXml.Parse("QQ",data)?.Title);
    }

    [Fact]
    public void Utf16WithoutBom()
    {
        var bytes=Encoding.Unicode.GetBytes("<toast><visual><binding><text>测试</text></binding></visual></toast>");
        Assert.Equal("测试",ToastXml.Parse("QQ",bytes)?.Title);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<toast><visual>")]
    [InlineData("<toast><text>outside</text></toast>")]
    [InlineData("<toast><visual><binding><text>  </text></binding></visual></toast>")]
    [InlineData("<tile><visual><binding><text>a</text></binding></visual></tile>")]
    [InlineData("<!DOCTYPE toast [<!ENTITY x 'external'>]><toast><visual><binding><text>&x;</text></binding></visual></toast>")]
    public void InvalidOrEmptyPayloadIgnored(string xml)=>Assert.Null(Read(xml));

    [Fact]
    public void LongEmojiNotSplit()
    {
        string prefix=new('x',319);
        Assert.Equal(prefix+"…",Text($"<text>T</text><text>{prefix}😀End</text>").Body);
    }

    [Theory]
    [InlineData("Tencent.WeChat",Source.Weixin)]
    [InlineData("Tencent.Weixin",Source.Weixin)]
    [InlineData("TencentTechnologyLtd.WeChat_wx123!App",Source.Weixin)]
    [InlineData("Tencent.QQNT",Source.QQ)]
    [InlineData("Tencent.QQ_qq123!App",Source.QQ)]
    [InlineData("AGY",Source.Antigravity)]
    [InlineData("electron.app.Antigravity",Source.Antigravity)]
    [InlineData("OpenAI.Codex_2p2nqsd0c76g0!App",Source.Codex)]
    [InlineData("OpenAI.CodexEvil",Source.System)]
    [InlineData("QQMusic",Source.System)]
    [InlineData("QQ_Music",Source.System)]
    [InlineData("WeixinShare_fv0hcek9q9tbw!WeixinShare",Source.System)]
    public void HandlerClassification(string id,Source source)
    {
        var notice=Read("<toast><visual><binding><text>T</text></binding></visual></toast>",id);
        Assert.Equal(source,notice?.Source);
    }
}

public class BurstTests
{
    readonly Notice flash=new(Source.Codex,Channel.Flash,"新活动","前往查看",123);
    readonly Notice session=new(Source.Codex,Channel.Session,"等待确认","摘要",0,2);
    readonly Notice toast=new(Source.Codex,Channel.Toast,"通知","真实正文");
    readonly Inbox inbox=new();

    [Theory]
    [InlineData(0,1,2)]
    [InlineData(1,0,2)]
    [InlineData(2,1,0)]
    [InlineData(2,0,1)]
    [InlineData(1,2,0)]
    [InlineData(0,2,1)]
    public void EveryOrderKeepsToastAndUrgency(int a,int b,int c)
    {
        Notice[] signals=[flash,session,toast];
        Assert.True(inbox.Push(signals[a],0));
        inbox.Push(signals[b],35);
        inbox.Push(signals[c],72);
        var merged=Assert.Single(inbox.Items);
        Assert.Equal(toast with {Priority=2,Window=c==0 ? 0 : 123},merged);
        Assert.False(inbox.Push(toast,80));
        Assert.False(inbox.Push(session,90));
        Assert.Single(inbox.Items);
    }

    [Theory]
    [InlineData(1599,1)]
    [InlineData(1600,2)]
    public void SessionToastMergeBoundary(int delta,int expected)
    {
        inbox.Push(session,1000);
        inbox.Push(toast,1000+delta);
        Assert.Equal(expected,inbox.Items.Length);
    }

    [Fact]
    public void SimultaneousDifferentToastsDoNotCollapse()
    {
        inbox.Push(flash,1);
        inbox.Push(toast,2);
        inbox.Push(toast with {Body="第二条"},2);
        Assert.Equal(["真实正文","第二条"],inbox.Items.Select(n=>n.Body));
    }
    [Fact]
    public void DifferentWindowIdsDoNotMerge()
    {
        inbox.Push(flash,0);
        inbox.Push(toast with {Window=321},1);
        Assert.Equal(2,inbox.Items.Length);
    }
    [Fact]
    public void DifferentSourcesDoNotMerge()
    {
        inbox.Push(session,10);
        inbox.Push(toast with {Source=Source.Antigravity},11);
        Assert.Equal(2,inbox.Items.Length);
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TitleOnlyPreservesUsefulSessionBody(bool first)
    {
        var empty=toast with {Body="点击查看详情"};
        inbox.Push(first?empty:session,1);
        inbox.Push(first?session:empty,2);
        Assert.Equal(toast with {Body=session.Body,Priority=2},Assert.Single(inbox.Items));
    }
    [Fact]
    public void UpgradeBeatsLowerPriorityBacklog()
    {
        inbox.Push(toast with {Source=Source.Weixin},0);
        inbox.Push(toast,10);
        inbox.Push(session,20);
        Assert.Equal(Source.Codex,inbox.Items[0].Source);
    }
}

public class SessionTests
{
    static Notice? Parse(string json)=>SessionFeed.Parse(Encoding.UTF8.GetBytes(json));

    [Theory]
    [InlineData("task_complete","last_agent_message","已完成回复",0)]
    [InlineData("turn_complete","summary","已完成回复",0)]
    [InlineData("turn_aborted","reason","任务已中止",2)]
    [InlineData("approval_required","message","等待你的确认",2)]
    [InlineData("exec_approval_request","reason","等待你的确认",2)]
    [InlineData("apply_patch_approval_request","reason","等待你的确认",2)]
    [InlineData("request_user_input","question","等待你的确认",2)]
    [InlineData("turn_failed","message","任务发生错误",2)]
    public void SummaryAllowlist(string type,string field,string label,int priority)
    {
        var notice=Parse($$$"""{"type":"event_msg","payload":{"type":"{{{type}}}","{{{field}}}":"真实摘要","command":"never display"}}""");
        Assert.Equal(new Notice(Source.Codex,Channel.Session,label,"真实摘要",0,priority),notice);
    }

    [Fact]
    public void DoesNotUseCommandOrArgumentsAsPreview()
    {
        Assert.Equal("点击返回会话",Parse("""{"type":"approval_required","command":"secret","arguments":"secret"}""")?.Body);
    }

    [Fact]
    public void TypeInEnvelope()
    {
        Assert.Equal("申请确认",Parse("""{"type":"approval_required","payload":{"reason":"申请确认"}}""")?.Body);
    }

    [Fact]
    public async Task ConcurrentRolloutsKeepEvenIdenticalApprovalsDistinct()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var events=new ConcurrentQueue<Notice>();
            using var feed=new SessionFeed(events.Enqueue,root.FullName,"",120);
            foreach(var file in new[]{"rollout-a.jsonl","rollout-b.jsonl"})
                File.WriteAllText(Path.Combine(root.FullName,file),"{\"type\":\"approval_required\",\"message\":\"同一提示\"}\n");
            for(int i=0;i<100 && events.Count<2;i++) await Task.Delay(25);
            Assert.Equal(2,events.Count);
            var inbox=new Inbox();
            foreach(var n in events) Assert.True(inbox.Push(n,Environment.TickCount64));
            Assert.Equal(2,inbox.Items.Select(x=>x.Session).Distinct().Count());
            Assert.DoesNotContain("session\"",System.Text.Json.JsonSerializer.Serialize(inbox.Items,Store.Json));
        }
        finally { root.Delete(true); }
    }

    [Fact]
    public async Task NewRolloutTemporarilyLockedByWriter()
    {
        var root=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N")));
        try
        {
            var result=new TaskCompletionSource<Notice>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var feed=new SessionFeed(n=>result.TrySetResult(n),root.FullName,Path.Combine(root.FullName,"absent"),80);
            var file=Path.Combine(root.FullName,"rollout-new.jsonl");
            using(var writer=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            {
                writer.Write("{\"type\":\"task_complete\",\"summary\":\"完成\"}\n"u8);
                writer.Flush();
                await Task.Delay(125);
                Assert.False(result.Task.IsCompleted);
            }
            var notice=await result.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal("完成",notice.Body);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("""{"payload":{"type":"user_message","message":"private"}}""")]
    [InlineData("""{"payload":{"type":"agent_message","message":"private"}}""")]
    [InlineData("""{"payload":{"type":9}}""")]
    [InlineData("""{"payload":false}""")]
    public void MalformedOrIrrelevantIgnored(string row)=>Assert.Null(Parse(row));

    [Fact]
    public async Task RealWatcherSkipsHistoryPreservesSplitUtf8AndIgnoresBrain()
    {
        var root=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N")));
        try
        {
            var sessions=root.CreateSubdirectory("sessions").FullName;
            var brain=root.CreateSubdirectory("brain").FullName;
            string file=Path.Combine(sessions,"rollout-one.jsonl");
            File.WriteAllText(file,"{\"payload\":{\"type\":\"turn_failed\"}}\n");
            var events=new ConcurrentQueue<Notice>();
            using var feed=new SessionFeed(events.Enqueue,sessions,brain,80);
            Assert.Contains("Codex 终态监听中",feed.Status);
            Assert.Contains("AGY 走系统通知",feed.Status);
            byte[] bytes=Encoding.UTF8.GetBytes("{\"payload\":{\"type\":\"task_complete\",\"last_agent_message\":\"完成\"}}\n");
            using(var stream=new FileStream(file,FileMode.Append,FileAccess.Write,FileShare.ReadWrite|FileShare.Delete))
            {
                int split=Array.IndexOf(bytes,(byte)0xe5)+1;
                stream.Write(bytes,0,split);
                stream.Flush();
                await Task.Delay(100);
                Assert.Empty(events);
                stream.Write(bytes,split,bytes.Length-split);
                stream.Flush();
            }
            File.WriteAllText(Path.Combine(brain,"task.md"),"# 计划更新\n不显示正文");
            for(int i=0;i<100 && !events.Any(n=>n.Source==Source.Codex);i++)
                await Task.Delay(20);
            Assert.Equal("完成",Assert.Single(events,n=>n.Source==Source.Codex).Body);
            Assert.DoesNotContain(events,n=>n.Source==Source.Antigravity);
            File.WriteAllText(file,"{\"type\":\"turn_aborted\"}\n");
            for(int i=0;i<100 && !events.Any(n=>n.Title=="任务已中止");i++) await Task.Delay(20);
            Assert.Single(events,n=>n.Title=="任务已中止");
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task OnlyBestTerminalEventSurvivesBurst(bool approval)
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var brain=root.CreateSubdirectory("brain").FullName;
            var sessions=root.CreateSubdirectory("sessions").FullName;
            var file=Path.Combine(sessions,"rollout-test.jsonl");
            var events=new ConcurrentQueue<Notice>();
            using var feed=new SessionFeed(events.Enqueue,sessions,brain,150);
            foreach(var ext in new[]{"md","json","jsonl","pb"})
                for(int i=0;i<5;i++) File.WriteAllText(Path.Combine(brain,$"{i}.{ext}"),"# 更新");
            foreach(var type in new[]{"tool_call","agent_message","error"})
                File.AppendAllText(file,$"{{\"type\":\"{type}\"}}\n");
            await Task.Delay(350);
            Assert.Empty(events);
            File.AppendAllText(file,"{\"type\":\"task_complete\",\"summary\":\"旧\"}\n");
            if(approval) File.AppendAllText(file,"{\"type\":\"approval_required\",\"message\":\"确认\"}\n");
            for(int i=0;i<3;i++) File.AppendAllText(file,"{\"type\":\"task_complete\",\"summary\":\"新\"}\n");
            for(int i=0;i<100 && events.IsEmpty;i++) await Task.Delay(20);
            await Task.Delay(250);
            var notice=Assert.Single(events);
            Assert.Equal(approval?"确认":"新",notice.Body);
            Assert.Equal(approval?2:0,notice.Priority);
        }
        finally { root.Delete(true); }
    }

    [Theory]
    [InlineData("新通知",true)]
    [InlineData("New notification",true)]
    [InlineData("Windows Toast",true)]
    [InlineData("Notification Center - New notification",false)]
    [InlineData("通知中心 - 新通知",false)]
    [InlineData("Start",false)]
    [InlineData("快速设置",false)]
    public void ShellWindowTitleFilter(string title,bool expected)=>Assert.Equal(expected,Taskbar.ToastTitle(title));
}
