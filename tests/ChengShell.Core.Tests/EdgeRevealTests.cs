using Xunit;

namespace ChengShell.Core.Tests;

public class EdgeRevealTests
{
    [Theory]
    [InlineData(true,0)]
    [InlineData(true,95)]
    [InlineData(true,960)]
    [InlineData(true,1810)]
    [InlineData(true,1909)]
    [InlineData(true,1919)]
    [InlineData(false,240)]
    [InlineData(false,960)]
    [InlineData(false,1680)]
    public void FullUpperSpanAndWideDockAtHighDpi(bool upper,int x)
    {
        var latch=new EdgeReveal();
        bool At(int time,int y,bool down=false)=>latch.SampleSurface(time,upper,x,
            upper?y:599-y,1920,600,1.5,920,64,down);
        Assert.False(At(0,10));
        Assert.False(At(1,0,true));
        Assert.True(At(10,0));
        Assert.True(At(220,4));
        Assert.True(At(950,upper?8:12));
        Assert.True(At(3600,upper?9:14));
        Assert.True(At(5200,upper?32:92));
        Assert.True(At(5300,255));
        Assert.False(At(5720,255));
        Assert.True(At(5860,14));
    }

    [Fact]
    public void ExcludesAdjacentScreenAndOutsideShelfTolerance()
    {
        var latch=new EdgeReveal();
        bool Sample(bool top,int x,int y)=>latch.SampleSurface(100,top,x,y,1920,600,1.5,920,48);
        Assert.False(Sample(true,-1,0));
        Assert.False(Sample(true,1920,0));
        Assert.False(Sample(true,500,3));
        Assert.False(Sample(false,960,600));
        Assert.False(Sample(false,232,599));
        Assert.False(Sample(false,1688,599));
        Assert.True(Sample(false,234,599));
    }
}
