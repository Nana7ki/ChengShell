using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using ChengShell.Native;
using Xunit;
using Xunit.Abstractions;

namespace ChengShell.Core.Tests;

public class WpnTests(ITestOutputHelper output)
{
    static byte[] SharedBytes(string path)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        var data=new byte[stream.Length];
        stream.ReadExactly(data);
        return data;
    }
    // Only the isolated fixture has a writable SQLite connection. Keep it open
    // across reads so the latest data lives exclusively in the WAL.
    sealed class Fixture : IDisposable
    {
        [DllImport("winsqlite3")] static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)] string path,out nint db);
        [DllImport("winsqlite3")] static extern int sqlite3_exec(nint db,[MarshalAs(UnmanagedType.LPUTF8Str)] string sql,nint fn,nint arg,nint err);
        [DllImport("winsqlite3")] static extern int sqlite3_close(nint db);
        readonly nint db;
        readonly DirectoryInfo root=Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory,Guid.NewGuid().ToString("N")));
        internal string FileName=>Path.Combine(root.FullName,"wpndatabase.db");
        internal Fixture()
        {
            Assert.Equal(0,sqlite3_open(FileName,out db));
            Run("""
                PRAGMA journal_mode=WAL;
                PRAGMA wal_autocheckpoint=0;
                CREATE TABLE NotificationHandler(RecordId INTEGER PRIMARY KEY, PrimaryId TEXT);
                CREATE TABLE Notification(Id INTEGER PRIMARY KEY, HandlerId INTEGER, Type TEXT, ArrivalTime INTEGER, Payload BLOB, DataVersion INTEGER DEFAULT 0);
                INSERT INTO NotificationHandler VALUES(5,'QQ'),(7,'微信'),(8,'Other');
                """);
        }
        internal void Run(string sql)=>Assert.Equal(0,sqlite3_exec(db,sql,0,0,0));
        internal void Add(int id,int handler=5,string type="toast")=>Run($"""
            INSERT INTO Notification(Id,HandlerId,Type,ArrivalTime,Payload)
            VALUES({id},{handler},'{type}',100,CAST('<toast><visual><binding template="ToastGeneric"><text>测试</text><text>消息{id}</text></binding></visual></toast>' AS BLOB));
            """);
        internal WpnSnapshot.Batch Read(HashSet<WpnSnapshot.Key>? seen)=>WpnSnapshot.Query(WpnSnapshot.Capture(FileName),seen);
        public void Dispose()
        {
            sqlite3_close(db);
            root.Delete(true);
        }
    }

    [Fact]
    public void AntigravityToastSurvivesWalJoin()
    {
        using var f=new Fixture();
        f.Run("INSERT INTO NotificationHandler VALUES(10,'electron.app.Antigravity')");
        var cursor=f.Read(null).Keys;
        f.Add(42,10);
        Assert.Equal(new Notice(Source.Antigravity,Channel.Toast,"测试","消息42"),
            Assert.Single(f.Read(cursor).Notices));
    }

    [Fact]
    public void JoinWalIgnoreTilesOrphansAndBrokenXml()
    {
        using var f=new Fixture();
        f.Add(1,7);
        f.Add(2,8);
        f.Add(3,5,"tile");
        f.Add(4,9);
        f.Run("INSERT INTO Notification VALUES(5,5,'toast',100,'<not-xml',0)");
        var batch=f.Read([]);
        Assert.Equal(3,batch.Keys.Count);
        Assert.Collection(batch.Notices,
            n=>Assert.Equal(new Notice(Source.Weixin,Channel.Toast,"测试","消息1"),n),
            n=>Assert.Equal(Source.System,n.Source));
    }

    [Fact]
    public void BaselineDoesNotReplayAndSameTimestampAndReplacedIdsWork()
    {
        using var f=new Fixture();
        f.Add(4);
        var baseline=f.Read(null);
        Assert.Empty(baseline.Notices);
        f.Add(1);
        var added=f.Read(baseline.Keys);
        Assert.Equal("消息1",Assert.Single(added.Notices).Body);
        Assert.Empty(f.Read(added.Keys).Notices);
        f.Run("UPDATE Notification SET DataVersion=1, Payload=replace(Payload,'消息1','更新') WHERE Id=1");
        Assert.Equal("更新",Assert.Single(f.Read(added.Keys).Notices).Body);
    }

    [Fact]
    public void NoWritesAndNoCheckpointLock()
    {
        using var f=new Fixture();
        f.Add(1);
        string path=f.FileName;
        byte[] db=SharedBytes(path),wal=SharedBytes(path+"-wal");
        Assert.Single(f.Read([]).Notices);
        Assert.Equal(db,SharedBytes(path));
        Assert.Equal(wal,SharedBytes(path+"-wal"));
        f.Run("PRAGMA wal_checkpoint(TRUNCATE)");
        Assert.Equal(0,new FileInfo(path+"-wal").Length);
        Assert.Single(f.Read([]).Notices);
        f.Add(2);
        Assert.Equal(2,f.Read([]).Notices.Count);
    }

    [Theory]
    [InlineData("partial")]
    [InlineData("salt")]
    [InlineData("checksum")]
    [InlineData("page")]
    public void LastInvalidFrameNeverBecomesVisible(string damage)
    {
        using var f=new Fixture();
        f.Add(1);
        int offset=(int)new FileInfo(f.FileName+"-wal").Length;
        f.Add(2);
        var wal=SharedBytes(f.FileName+"-wal");
        if(damage=="partial") Array.Resize(ref wal,wal.Length-1);
        else wal[offset+(damage switch {"salt"=>8,"checksum"=>16,_=>100})]^=1;
        var image=WpnSnapshot.Replay(SharedBytes(f.FileName),wal);
        Assert.Equal("消息1",Assert.Single(WpnSnapshot.Query(image,[]).Notices).Body);
        Assert.Equal(2,f.Read([]).Notices.Count);
    }

    [Fact]
    public void TornWalHeaderRejected()
    {
        using var f=new Fixture();
        var wal=SharedBytes(f.FileName+"-wal");
        wal[16]^=1;
        Assert.Throws<InvalidDataException>(()=>WpnSnapshot.Replay(SharedBytes(f.FileName),wal));
    }

    [Fact]
    public async Task LiveWatcherWhileWriterStaysOpen()
    {
        using var f=new Fixture();
        f.Add(1);
        var messages=new ConcurrentQueue<Notice>();
        using var monitor=new WpnFeed(f.FileName,messages.Enqueue);
        Assert.Equal("wpndatabase 只读监听中",monitor.Start());
        Assert.Empty(messages);
        f.Add(2,8);
        f.Add(3);
        f.Add(4);
        for(int i=0;i<100 && messages.Count<2;i++) await Task.Delay(20);
        Assert.Equal(["消息3","消息4"],messages.Select(m=>m.Body));
        monitor.Start();
        Assert.Equal(2,messages.Count);
        monitor.Dispose();
        f.Add(5);
        Assert.Equal("wpndatabase 已停止",monitor.Start());
        Assert.Equal(2,messages.Count);
    }

    [Fact]
    public void SystemDeliveryRequiresAnOptIn()
    {
        using var f=new Fixture();
        var messages=new ConcurrentQueue<Notice>();
        using var monitor=new WpnFeed(f.FileName,messages.Enqueue);
        monitor.Start();
        f.Add(1,8);
        monitor.Start();
        Assert.Empty(messages);
        monitor.IncludeSystemNotifications=true;
        f.Add(2,8);
        monitor.Start();
        Assert.Equal(new Notice(Source.System,Channel.Toast,"测试","消息2"),Assert.Single(messages));
    }

    [Fact]
    public void WriterCanCheckpointBetweenPollingBursts()
    {
        using var f=new Fixture();
        var messages=new ConcurrentQueue<Notice>();
        using var monitor=new WpnFeed(f.FileName,messages.Enqueue);
        monitor.Start();
        for(int i=0;i<24;i++)
        {
            f.Add(i);
            if(i%6==0) f.Run("PRAGMA wal_checkpoint(TRUNCATE)");
            if(i%4==0) monitor.Start();
        }
        monitor.Start();
        Assert.Equal(Enumerable.Range(0,24).Select(i=>"消息"+i),messages.Select(m=>m.Body));
    }

    [Fact]
    public async Task MissingDatabaseRecoversWithoutReplayingHistory()
    {
        using var f=new Fixture();
        var path=Path.Combine(Path.GetDirectoryName(f.FileName)!,"recovered.db");
        var messages=new ConcurrentQueue<Notice>();
        using var monitor=new WpnFeed(path,messages.Enqueue);
        Assert.Contains("重试",monitor.Start());
        f.Add(1);
        f.Run("PRAGMA wal_checkpoint(TRUNCATE)");
        File.Copy(f.FileName,path);
        for(int i=0;i<140 && !monitor.Status.Contains("监听中");i++) await Task.Delay(20);
        Assert.Equal("wpndatabase 只读监听中",monitor.Status);
        Assert.Empty(messages);
    }

    [Fact]
    public async Task RealWindowsNotificationSnapshotCountsOnly()
    {
        // Run on a provisioned desktop. No private values in assertion diagnostics.
        var bytes=WpnSnapshot.Capture(WpnSnapshot.SystemPath);
        var batch=WpnSnapshot.Query(bytes,[]);
        Assert.True(batch.Keys.Count>0);
        Assert.True(batch.Notices.Count>0);
        Assert.True(batch.Notices.Count(n=>n.Body.Length>0 && n.Body!="点击查看详情")>0);
        Assert.Empty(WpnSnapshot.Query(bytes,batch.Keys).Notices);
        output.WriteLine($"joined={batch.Keys.Count} parsed={batch.Notices.Count} "+
            string.Join(" ",batch.Notices.GroupBy(n=>n.Source).Select(g=>$"{g.Key}={g.Count()}")));
        using var feed=new ToastFeed(_=>{});
        string status=await feed.Check(false);
        output.WriteLine(status);
        Assert.Contains("wpndatabase 只读监听中",status);
    }
}
