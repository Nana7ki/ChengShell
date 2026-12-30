using ChengShell.Host;
using Xunit;

namespace ChengShell.Core.Tests;

public sealed class QuotaBridgeTests : IDisposable
{
    readonly string dir=Directory.CreateTempSubdirectory().FullName;
    readonly Dictionary<string,string> env=new();
    string Data=>Path.Combine(dir,"data");
    string Config=>Path.Combine(Data,"quota-source.json");
    string Cache=>Path.Combine(Data,"quota-cache.json");
    string? Get(string name)=>env.GetValueOrDefault(name);
    string MakeSource(string name)
    {
        var root=Path.Combine(dir,name);
        Directory.CreateDirectory(Path.Combine(root,"electron","providers"));
        Directory.CreateDirectory(Path.Combine(root,"config"));
        File.WriteAllText(Path.Combine(root,"config","providers.json"),"{}");
        File.WriteAllText(Path.Combine(root,"node.exe"),"");
        return root;
    }
    public QuotaBridgeTests()=>Directory.CreateDirectory(Data);
    [Fact]
    public void RejectsProviderPathsInSummaryAndAcceptsNormalUnits()
    {
        string Summary(string value)=>System.Text.Json.JsonSerializer.Serialize(
            new{items=new[]{new{id="demo",details=new[]{new{label="status",value}}}}});
        Assert.Null(QuotaBridge.ReadSummary(Summary(Path.Combine(dir,"provider.json"))));
        Assert.Null(QuotaBridge.ReadSummary(Summary(@"\\host\share")));
        Assert.Null(QuotaBridge.ReadSummary("not-json"));
        Assert.NotNull(QuotaBridge.ReadSummary(Summary("80/100")));
    }

    public void Dispose()=>Directory.Delete(dir,true);

    [Fact]
    public void OverridesAreIndependentAndExplicitMissingNodeFailsClosed()
    {
        var a=MakeSource("local demo");
        var b=MakeSource("other");
        var node=Path.Combine(a,"node.exe");
        File.WriteAllText(Config,System.Text.Json.JsonSerializer.Serialize(new{root=a,node}));
        env["PATH"]=b;
        Assert.Equal(new QuotaSource(a,node),QuotaSource.Resolve(Data,Get));
        env["CHENGSHELL_QUOTA_ROOT"]=b;
        Assert.Equal(new QuotaSource(b,node),QuotaSource.Resolve(Data,Get));
        env["CHENGSHELL_NODE"]=Path.Combine(b,"node.exe");
        Assert.Equal(new QuotaSource(b,env["CHENGSHELL_NODE"]),QuotaSource.Resolve(Data,Get));
        env["CHENGSHELL_NODE"]=Path.Combine(b,"missing.exe");
        Assert.Null(QuotaSource.Resolve(Data,Get));
    }

    [Fact]
    public void PathSkipsRelativeDirectoriesAndResolvesQuotedAbsoluteEntry()
    {
        var root=MakeSource("demo path");
        env["CHENGSHELL_QUOTA_ROOT"]=root;
        Assert.Null(QuotaSource.Resolve(Data,Get));
        env["PATH"]=".;relative;\""+root+"\"";
        Assert.Equal(Path.Combine(root,"node.exe"),QuotaSource.Resolve(Data,Get)?.Node);
        File.Delete(Path.Combine(root,"config","providers.json"));
        Assert.Null(QuotaSource.Resolve(Data,Get));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{\"root\":123}")]
    [InlineData("{\"root\":\"relative\"}")]
    public async Task MissingOrInvalidConfigNeverLeaksOldCacheOrPaths(string? json)
    {
        if(json!=null) File.WriteAllText(Config,json);
        const string old="{\"items\":[\"stale\"]}";
        File.WriteAllText(Cache,old);
        var bridge=new QuotaBridge(Cache,Get);
        const string empty="{\"items\":[],\"configured\":false}";
        Assert.Equal(empty,bridge.Cached()?.ToJsonString());
        Assert.Equal(empty,(await bridge.RefreshAsync())?.ToJsonString());
        Assert.Equal(old,File.ReadAllText(Cache));
    }
}
