using System.Runtime.InteropServices;
using ChengShell.Native;
using Xunit;

namespace ChengShell.Core.Tests;

public class PlacementJournalTests
{
    static PlacementJournal.Entry Sample(int left=60)=>new() {
        Pid=7,Thread=8,Class=9,Started=123456,Dpi=120,Show=3,Zoomed=1,X=23,Y=65,
        Normal=new Rect{Left=left,Top=80,Right=920,Bottom=700}
    };

    [Fact]
    public void OnlyCommittedSessionPlacementsOutliveTheWriter()
    {
        var key="ChengShell.Tests."+Guid.NewGuid().ToString("N");
        Assert.Null(PlacementJournal.Open(key));
        Assert.True(Marshal.SizeOf<PlacementJournal.Entry>()<=120);
        using(var writer=PlacementJournal.Create(key))
        {
            using var guard=PlacementJournal.Open(key)!;
            Assert.Empty(guard.Entries());
            writer.Store(1,Sample());
            writer.Store(1,Sample(500));
            writer.Store(2,Sample(600));
            writer.Forget(2);
            writer.Store(3,Sample(90));
            var rows=guard.Entries().ToDictionary(e=>e.Id,e=>e.Record);
            Assert.Equal(2,rows.Count);
            Assert.Equal(60,rows[1].Snapshot.NormalRect.Left);
            Assert.Equal(90,rows[3].Snapshot.NormalRect.Left);
            Assert.True(rows[1].Snapshot.WasZoomed);
            Assert.Equal(23,rows[1].Snapshot.WorkspaceX);
            Assert.Equal(65,rows[1].Snapshot.WorkspaceY);
            writer.Clear();
            Assert.Empty(guard.Entries());
            writer.Store(4,Sample());
            writer.Dispose();
            Assert.Equal(4,Assert.Single(guard.Entries()).Id);
        }
        Assert.Null(PlacementJournal.Open(key));
    }

    [Fact]
    public void AReusedWindowOrDifferentMonitorScaleIsNeverRestored()
    {
        var row=Sample();
        Assert.True(row.SameOwner(7,8,123456,9,120));
        Assert.False(row.SameOwner(17,8,123456,9,120));
        Assert.False(row.SameOwner(7,18,123456,9,120));
        Assert.False(row.SameOwner(7,8,123457,9,120));
        Assert.False(row.SameOwner(7,8,123456,19,120));
        Assert.False(row.SameOwner(7,8,123456,9,144));
        Assert.False(default(PlacementJournal.Entry).SameOwner(0,0,0,0,0));
    }

    [Theory]
    [InlineData(350,65,1897,1177,true)]
    [InlineData(350,65,1180,1177,true)]
    [InlineData(1190,65,1897,616,true)]
    [InlineData(1190,626,1897,1177,true)]
    [InlineData(400,260,1250,950,false)]
    [InlineData(50,65,1897,1177,false)]
    [InlineData(350,200,1300,1000,false)]
    [InlineData(2100,65,2720,870,false)]
    public void EmergencyRestorationLeavesIndependentWindowsAlone(int l,int t,int r,int b,bool expected)
    {
        var area=new Taskbar.Rect{Left=350,Top=65,Right=1897,Bottom=1177};
        Assert.Equal(expected,PlacementJournal.IsStageFrame(new Rect{Left=l,Top=t,Right=r,Bottom=b},area));
    }
}
