using ChengShell.Native;
using Xunit;

namespace ChengShell.Core.Tests;

public class WindowSearchTests
{
    static readonly AppWindow sheet=new(42,"WPS 表格","月度报表.xlsx",Path.GetFullPath(@"apps\et.exe"),"",null,false,true){ProcessId=30};
    static readonly AppWindow other=sheet with {Id=45,Title="工作计划.xlsx", Minimized=false};

    [Theory]
    [InlineData("报表")]
    [InlineData("ydbb")]
    [InlineData("baobiao")]
    [InlineData("月度报表.xlsx")]
    public void FindsMinimizedDocument(string query)
    {
        var index=new WindowSearch();
        Assert.Equal(sheet,Assert.Single(index.Match([other,sheet],query)).Window);
    }

    [Theory]
    [InlineData("")]
    [InlineData("et")]
    [InlineData("WPS")]
    public void SameApplicationKeepsSnapshotOrder(string query)
    {
        var index=new WindowSearch();
        AppWindow[] windows=[other,sheet];
        Assert.Equal(windows,index.Match(windows,query).Select(m=>m.Window));
    }

    [Fact] public void TitleChangeReplacesIndex()
    {
        var index=new WindowSearch();
        Assert.Single(index.Match([sheet],"月度"));
        Assert.Empty(index.Match([sheet with {Title="新建工作簿"}],"月度"));
    }

    [Fact] public void SamePidAndHandleStillRejectsNewLifetime()
    {
        Assert.False(WindowSearch.SameTarget(sheet,sheet with {Started=10}));
        Assert.False(WindowSearch.SameTarget(sheet,sheet with {Instance=7}));
    }
    [Fact] public void PluginReloadAlsoRequiresAnExactLabel()
    {
        var key=new SearchKey("更新本地扩展");
        Assert.True(key.CommandScore("control","更新")>0);
        Assert.Equal(0,key.CommandScore("reload","更新"));
        Assert.True(key.CommandScore("reload","更新本地扩展")>0);
        Assert.Equal(0,new SearchKey("还原原生桌面","restore").CommandScore("restore","res"));
    }
    [Fact] public void AmbiguousNoticeCannotSilentlyChooseFirstWindow()
    {
        var a=sheet with {Source=Source.Codex};
        var b=other with {Source=Source.Codex};
        Assert.Equal(ActivationResult.Ambiguous,WindowActivation.Resolve([a,b],Source.Codex,0).Failure);
        Assert.Equal(ActivationResult.Missing,WindowActivation.Resolve([a,b],Source.Codex,777).Failure);
        Assert.Equal(b,WindowActivation.Resolve([a,b],Source.Codex,b.Id).Target);
    }
    [Fact] public void RecycledOrMissingHandleCannotResolve()
    {
        Assert.True(WindowSearch.SameTarget(sheet,sheet with {Title="新标题"}));
        Assert.False(WindowSearch.SameTarget(sheet,other));
        Assert.False(WindowSearch.SameTarget(sheet,sheet with {ProcessId=31}));
        Assert.False(WindowSearch.SameTarget(sheet,sheet with {Path="other.exe"}));
        Assert.False(WindowSearch.IsCurrent(sheet,[]));
    }
}
