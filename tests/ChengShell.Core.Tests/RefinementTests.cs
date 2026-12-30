using ChengShell.Core;
using Xunit;

namespace ChengShell.Core.Tests;

public class RefinementTests
{
    [Theory]
    [InlineData(6,48)]
    [InlineData(9,94)]
    public void GapOnlyHoldsAnAlreadyRevealedBar(int gap,int depth)
    {
        var edge=new EdgeReveal();
        bool At(int time,double y,int x=0)=>edge.Sample(time,y,x,400,depth);
        Assert.False(At(0,gap));
        Assert.False(At(1,0,401));
        Assert.False(At(2,-1));
        Assert.False(edge.Sample(3,0,0,400,depth,true));
        Assert.True(At(4,.5));
        Assert.True(At(200,depth+30));
        Assert.True(At(675,depth+30));
        Assert.True(At(750,depth+30));
        Assert.True(At(1090,gap));
        Assert.True(At(4500,gap-1));
        Assert.True(At(5000,depth));
        Assert.True(At(5010,depth+1));
        Assert.True(At(5429,depth+1));
        Assert.False(At(5430,depth+1));
        Assert.True(At(5620,gap+2));
        edge.Reset();
        Assert.False(At(5621,gap));
    }

    [Fact]
    public void CatchWindowExpiresAndLeavingSideStartsDwellAgain()
    {
        var edge=new EdgeReveal();
        bool At(int ms,int x,int y=4)=>edge.Sample(ms,y,x,200,60);
        Assert.True(At(0,0,0));
        Assert.True(At(700,205));
        Assert.True(At(1110,190));
        Assert.True(At(1120,210));
        Assert.True(At(1450,210));
        Assert.False(At(1540,210));
        Assert.False(At(1901,100));
        Assert.True(At(1902,100,0));
    }

    [Theory]
    [InlineData(Delivery.Allow,Delivery.Allow,AlertPolicy.Allow)]
    [InlineData(Delivery.Silent,Delivery.Allow,AlertPolicy.DoNotDisturb)]
    [InlineData(Delivery.Blocked,Delivery.Allow,AlertPolicy.Blocked)]
    [InlineData(Delivery.Allow,Delivery.Silent,AlertPolicy.Silent)]
    [InlineData(Delivery.Silent,Delivery.Blocked,AlertPolicy.Blocked)]
    [InlineData(Delivery.Blocked,Delivery.Silent,AlertPolicy.Blocked)]
    public void GlobalDoesNotOverwriteIndividualChoice(Delivery global,Delivery individual,AlertPolicy effective)
    {
        var local=NotificationPolicy.Set(new(),Source.QQ,individual);
        var config=NotificationPolicy.Set(local,null,global);
        Assert.Equal(global,NotificationPolicy.Preference(config));
        Assert.Equal(individual,NotificationPolicy.Preference(config,Source.QQ));
        Assert.Equal(effective,NotificationPolicy.For(config,Source.QQ,false));
        Assert.Equal(effective==AlertPolicy.Allow,NotificationPolicy.Reveal(effective,2));
        config=NotificationPolicy.Set(config,null,Delivery.Allow);
        Assert.Equal(individual,NotificationPolicy.Preference(config,Source.QQ));
        Assert.Equal(AlertPolicy.PriorityOnly,NotificationPolicy.For(config,Source.Codex,true));
    }

    [Fact]
    public void BlockingDropsNewSignalsSilenceStoresAndReenablingDoesNotReplay()
    {
        var inbox=new Inbox();
        var config=new Settings();
        var notice=new Notice(Source.Weixin,Channel.Toast,"消息","正文",Priority:2);
        AlertPolicy Mode()=>NotificationPolicy.For(config,Source.Weixin,true);
        config=NotificationPolicy.Set(config,Source.Weixin,Delivery.Blocked);
        Assert.False(inbox.Receive(notice,1,Mode(),out bool show));
        Assert.False(show);
        Assert.Empty(inbox.Items);
        config=NotificationPolicy.Set(config,Source.Weixin,Delivery.Silent);
        Assert.True(inbox.Receive(notice,2,Mode(),out show));
        Assert.False(show);
        Assert.Single(inbox.Items);
        config=NotificationPolicy.Set(config,null,Delivery.Blocked);
        Assert.False(inbox.Receive(notice with {Body="第二条"},3,Mode(),out show));
        Assert.False(show);
        Assert.Single(inbox.Items);
        config=NotificationPolicy.Set(NotificationPolicy.Set(config,null,Delivery.Allow),Source.Weixin,Delivery.Allow);
        Assert.False(inbox.Receive(notice,4,Mode(),out show));
        Assert.False(show);
        Assert.True(inbox.Receive(notice with {Body="第三条"},5,Mode(),out show));
        Assert.True(show);
        Assert.Equal(2,inbox.Items.Length);
    }

    [Fact]
    public void HostOnlyProbeChecksFocusAndAllFourDistinctSources()
    {
        var box=new Inbox();
        void Receive(Notice n)
        {
            Assert.Equal(Channel.Test,n.Channel);
            Assert.True(box.Push(n,1000));
        }
        Assert.Throws<InvalidOperationException>(()=>NotificationProbe.Inject(false,false,Receive));
        Assert.Throws<InvalidOperationException>(()=>NotificationProbe.Inject(true,true,Receive));
        Assert.Empty(box.Items);
        NotificationProbe.Inject(true,false,Receive,true);
        var one=Assert.Single(box.Items);
        Assert.Equal(Source.Weixin,one.Source);
        Assert.False(NotificationPolicy.Reveal(NotificationPolicy.For(new(),one.Source,true),one.Priority));
        box.Dismiss(0);
        NotificationProbe.Inject(true,false,Receive);
        Assert.Equal(new[]{Source.Weixin,Source.QQ,Source.Antigravity,Source.Codex},box.Items.Select(n=>n.Source));
        Assert.Equal(4,box.Keys.Distinct().Count());
    }

    [Theory]
    [InlineData("卸载微信","卸载.lnk","weixin")]
    [InlineData("Help Center","help.lnk","")]
    [InlineData("系统配置","msconfig.exe","")]
    [InlineData("Services",@"Administrative Tools\Services.lnk","")]
    [InlineData("浏览器","Edge.lnk","unins000")]
    [InlineData("组件服务","服务.lnk","")]
    public void MaintenanceEntriesAreNeverSuggestedButStillSearchable(string name,string target,string alias)
    {
        if(target.Contains(Path.DirectorySeparatorChar)) target=Path.GetFullPath(target);
        var item=new HomeApp(name,target,LauncherHome.Utility(name,target,alias));
        Assert.Empty(LauncherHome.Select([item],[item],[new(target,20,1234)],1250));
        Assert.Equal(1000,new SearchKey(name,alias).Score(name));
    }

    [Fact]
    public void HomeUsesPinsAndDecayedHistoryNotShortestNames()
    {
        HomeApp App(string name)=>new(name,name+".exe",LauncherHome.Utility(name,name+".exe"));
        var pin=App("工作台");
        var recent=App("我的图形设计工具");
        var old=App("老应用");
        var apps=new[]{App("X"),App("Y"),App("计算器"),App("终端"),App("工作台"),recent,old};
        var ranked=LauncherHome.Select([pin],apps,[new(old.Target,30,1),new(recent.Target,1,9999999)],10000000);
        Assert.Equal(pin,ranked[0].App);
        Assert.Equal(recent,ranked[1].App);
        Assert.Equal(old,ranked[2].App);
        Assert.Equal(5,ranked.Length);
        Assert.Equal(5,ranked.Select(x=>x.App.Label).Distinct().Count());
        Assert.DoesNotContain(ranked,x=>x.App.Label.Length==1);
        AppUse[] history=[];
        for(int i=0;i<50;i++) history=LauncherHome.Record(history,i+".exe",i+1);
        history=LauncherHome.Record(history,"49.EXE",55);
        Assert.Equal(40,history.Length);
        Assert.Equal(2,history[0].Count);
        Assert.DoesNotContain(history,x=>x.Target=="0.exe");
    }

    [Fact]
    public void LocalOnlyWorkspaceRejectsScriptsAndNeverDeletesOriginal()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string file=Path.Combine(root.FullName,"文档 1.pdf"),script=Path.Combine(root.FullName,"tool.cmd");
            File.WriteAllText(file,"test");
            File.WriteAllText(script,"test");
            var config=Workspace.Add(new(),[script,file,file.ToUpperInvariant(),root.FullName,root.FullName+@"\.",
                "relative","shell:AppsFolder",@"\\host\share","//host/share",file+":data",@"\\?\"+Path.GetFullPath("Docs")]);
            Assert.Equal(2,config.Workspace.Length);
            Assert.Equal(root.FullName,Assert.Single(config.Folders));
            Assert.Equal(file,config.Workspace[0].Path);
            Assert.Same(config,Workspace.Manage(config,"not a key",false));
            config=Workspace.Manage(config,root.FullName,false);
            Assert.True(config.Workspace[0].Folder);
            config=Workspace.Manage(config,file,true);
            Assert.Single(config.Workspace);
            Assert.True(File.Exists(file));
            Assert.Equal("explorer.exe",Assert.Single(config.Pins));
            Assert.Empty(Workspace.Manage(config,root.FullName,true).Normalize().Folders);
        }
        finally {root.Delete(true);}
    }

    [Fact]
    public void StoreRoundTripMigratesFoldersKeepsOrderAndPolicyWithoutDuplicateModes()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            var store=new Store(Path.Combine(root.FullName,"prefs.json"));
            var original=new Settings {Folders=[root.FullName],Muted=[Source.QQ],Silent=[Source.QQ]};
            store.Save(original);
            var config=store.Load();
            Assert.True(Assert.Single(config.Workspace).Folder);
            Assert.Empty(config.Silent);
            Assert.Equal(Delivery.Blocked,NotificationPolicy.Preference(config,Source.QQ));
            config=NotificationPolicy.Set(config,Source.QQ,Delivery.Silent);
            config=NotificationPolicy.Set(config,Source.Codex,Delivery.Blocked);
            config=NotificationPolicy.Set(config,null,Delivery.Blocked);
            var files=Enumerable.Range(0,30).Select(i=>Path.Combine(root.FullName,i+".txt")).ToArray();
            foreach(string file in files) File.WriteAllText(file,"test");
            config=Workspace.Add(config,files);
            store.Save(config with {RecentApps=[new("Editor.exe",4,9876)]});
            var restored=store.Load();
            Assert.Equal(Workspace.Limit,restored.Workspace.Length);
            Assert.Equal(config.Workspace,restored.Workspace);
            Assert.Equal(root.FullName,Assert.Single(restored.Folders));
            Assert.Equal(new AppUse("Editor.exe",4,9876),Assert.Single(restored.RecentApps));
            Assert.Equal(Delivery.Silent,NotificationPolicy.Preference(restored,Source.QQ));
            Assert.Equal(Source.Codex,Assert.Single(restored.Blocked));
            Assert.True(restored.BlockAll);
            Assert.Equal(Delivery.Allow,NotificationPolicy.Preference(restored,Source.Weixin));
        }
        finally {root.Delete(true);}
    }

    [Fact]
    public void LauncherCustomItemsNormalizeToggleReorderAndPersist()
    {
        var root=Directory.CreateTempSubdirectory();
        try
        {
            string note=Path.Combine(root.FullName,"notes.md");
            string script=Path.Combine(root.FullName,"danger.bat");
            File.WriteAllText(note,"hello");
            File.WriteAllText(script,"echo hi");
            string appId=@"shell:AppsFolder\Microsoft.WindowsTerminal_8wekyb3d8bbwe!App";
            var normalized=LauncherHome.NormalizeItems([
                "explorer.exe","EXPLORER.EXE",appId,root.FullName,root.FullName+@"\",note,script,@"\\server\share"
            ]);
            Assert.Equal(["explorer.exe",appId,root.FullName,note],normalized);

            var reordered=LauncherHome.ReorderItem(normalized,note,-1);
            Assert.Equal(["explorer.exe",appId,note,root.FullName],reordered);

            var promoted=LauncherHome.ReorderItem(reordered,root.FullName,int.MinValue);
            Assert.Equal([root.FullName,"explorer.exe",appId,note],promoted);

            var removed=LauncherHome.ToggleItem(promoted,appId);
            Assert.Equal([root.FullName,"explorer.exe",note],removed);

            var readded=LauncherHome.ToggleItem(removed,appId);
            Assert.Equal([root.FullName,"explorer.exe",note,appId],readded);

            var store=new Store(Path.Combine(root.FullName,"launcher.json"));
            store.Save(new Settings {LauncherItems=readded});
            var loaded=store.Load();
            Assert.Equal(readded,loaded.LauncherItems);
        }
        finally {root.Delete(true);}
    }

    [Fact]
    public void LightPaletteRemainsBrightAndReadable()
    {
        var light=Palette.Create(new(146,112,226),new Settings {Dark=false,Opacity=81,Warmth=19});
        var bg=ParseHex(light.Base);
        var fg=ParseHex(light.Text);
        Assert.True(bg.Lch().L>=0.97,$"Expected bright light base, got L={bg.Lch().L:F3} ({light.Base})");
        Assert.True(bg.Contrast(fg)>=7.0,$"Expected AAA contrast, got {bg.Contrast(fg):F2}");
    }

    static Rgb ParseHex(string hex)=>new(
        Convert.ToByte(hex.Substring(1,2),16),
        Convert.ToByte(hex.Substring(3,2),16),
        Convert.ToByte(hex.Substring(5,2),16));
}
