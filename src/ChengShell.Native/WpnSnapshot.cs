using System.Buffers.Binary;

namespace ChengShell.Native;

// The original DB and WAL are only ever opened as shared byte streams. SQLite
// sees a private, read-only, in-memory image and never creates a journal or SHM.
internal static class WpnSnapshot
{
    internal static readonly string SystemPath=Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Microsoft","Windows","Notifications","wpndatabase.db");

    const int MaxBytes=128*1024*1024;
    static byte[] Read(string file,int limit=MaxBytes)
    {
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        if(stream.Length>MaxBytes && limit==MaxBytes) throw new InvalidDataException("Snapshot too large");
        var data=new byte[Math.Min(limit,stream.Length)];
        stream.ReadExactly(data);
        return data;
    }

    static byte[] Wal(string path,int limit)
    {
        try { return Read(path+"-wal",limit); }
        catch(FileNotFoundException) { return []; }
    }

    internal static byte[] Capture(string path)
    {
        var generation=Wal(path,32);
        var db=Read(path);
        var wal=Wal(path,MaxBytes);
        if(!generation.AsSpan().SequenceEqual(wal.AsSpan(0,Math.Min(32,wal.Length))) ||
            !generation.AsSpan().SequenceEqual(Wal(path,32)))
            throw new IOException("WAL rotated");
        return Replay(db,wal);
    }

    static uint Big(ReadOnlySpan<byte> bytes)=>BinaryPrimitives.ReadUInt32BigEndian(bytes);

    // SQLite file format sections 4.1-4.5. A recycled WAL can have old
    // frames after the valid prefix. Never apply an unterminated transaction.
    internal static byte[] Replay(byte[] db,ReadOnlySpan<byte> wal)
    {
        if(db.Length<100 || !db.AsSpan().StartsWith("SQLite format 3\0"u8)) throw new InvalidDataException();
        int size=BinaryPrimitives.ReadUInt16BigEndian(db.AsSpan(16));
        if(size==1) size=65536;
        if(size<512 || (size&(size-1))!=0 || db.Length%size!=0) throw new InvalidDataException();
        if(wal.IsEmpty) return db;
        if(wal.Length<32 || Big(wal) is not (0x377f0682 or 0x377f0683) ||
            Big(wal[4..])!=3007000 || Big(wal[8..])!=size) throw new InvalidDataException();

        bool little=Big(wal)==0x377f0682;
        uint s0=0,s1=0;
        uint Word(ReadOnlySpan<byte> bytes)=>little ? BinaryPrimitives.ReadUInt32LittleEndian(bytes) : Big(bytes);
        void Accumulate(ReadOnlySpan<byte> bytes)
        {
            for(int i=0;i<bytes.Length;i+=8)
            {
                s0=unchecked(s0+Word(bytes[i..])+s1);
                s1=unchecked(s1+Word(bytes[(i+4)..])+s0);
            }
        }
        Accumulate(wal[..24]);
        if(s0!=Big(wal[24..]) || s1!=Big(wal[28..])) throw new InvalidDataException();

        int last=0,length=db.Length,stride=24+size;
        for(int i=32;i<=wal.Length-stride;i+=stride)
        {
            var frame=wal.Slice(i,stride);
            if(!frame[8..16].SequenceEqual(wal[16..24])) break;
            Accumulate(frame[..8]);
            Accumulate(frame[24..]);
            if(Big(frame[16..])!=s0 || Big(frame[20..])!=s1) break;
            if(Big(frame)==0) throw new InvalidDataException();
            uint commit=Big(frame[4..]);
            if(commit==0) continue;
            if(commit>MaxBytes/size) throw new InvalidDataException();
            length=(int)commit*size;
            last=i;
        }
        if(db.Length!=length) Array.Resize(ref db,length);
        for(int i=32;i<=last;i+=stride)
        {
            uint page=Big(wal[i..]);
            if(page<=length/size)
                wal.Slice(i+24,size).CopyTo(db.AsSpan(((int)page-1)*size));
        }
        return db;
    }

    const string Sqlite="winsqlite3.dll";
    [DllImport(Sqlite)] static extern int sqlite3_open_v2(string name,out nint db,int flags,nint vfs);
    [DllImport(Sqlite)] static extern int sqlite3_deserialize(nint db,string schema,nint bytes,long length,long max,uint flags);
    [DllImport(Sqlite)] static extern int sqlite3_prepare_v2(nint db,string sql,int length,out nint statement,nint tail);
    [DllImport(Sqlite)] static extern int sqlite3_step(nint statement);
    [DllImport(Sqlite)] static extern nint sqlite3_column_blob(nint statement,int column);
    [DllImport(Sqlite)] static extern int sqlite3_column_bytes(nint statement,int column);
    [DllImport(Sqlite)] static extern long sqlite3_column_int64(nint statement,int column);
    [DllImport(Sqlite)] static extern nint sqlite3_column_text(nint statement,int column);
    [DllImport(Sqlite)] static extern int sqlite3_finalize(nint statement);
    [DllImport(Sqlite)] static extern int sqlite3_close(nint db);

    internal record struct Key(long Id,long Arrival,long Version);
    internal record Batch(HashSet<Key> Keys,List<Notice> Notices);
    internal static Batch Query(byte[] image,HashSet<Key>? previous)
    {
        const string query="""
            SELECT n.Id, n.ArrivalTime, n.DataVersion, h.PrimaryId, n.Payload
            FROM Notification n JOIN NotificationHandler h ON n.HandlerId=h.RecordId
            WHERE n.Type='toast' COLLATE NOCASE AND n.Payload IS NOT NULL
            ORDER BY n.ArrivalTime, n.Id
            """;
        // sqlite3_deserialize needs the self-contained image in rollback format.
        // Padding and the header adjustment are confined to this private copy.
        int length=image.Length;
        if(length<100) throw new InvalidDataException();
        var buffer=GC.AllocateArray<byte>(length+32,pinned:true);
        image.CopyTo(buffer,0);
        buffer[18]=buffer[19]=1;
        nint db=0,statement=0;
        static void Check(int rc)
        {
            if(rc!=0) throw new InvalidDataException($"SQLite {rc}");
        }
        try
        {
            Check(sqlite3_open_v2(":memory:",out db,2|4,0));
            Check(sqlite3_deserialize(db,"main",Marshal.UnsafeAddrOfPinnedArrayElement(buffer,0),
                length,length,4 /* SQLITE_DESERIALIZE_READONLY */));
            Check(sqlite3_prepare_v2(db,query,-1,out statement,0));
            Batch result=new([],[]);
            int rc;
            while((rc=sqlite3_step(statement))==100)
            {
                Key key=new(sqlite3_column_int64(statement,0),sqlite3_column_int64(statement,1),
                    sqlite3_column_int64(statement,2));
                result.Keys.Add(key);
                // A null cursor establishes the baseline without decoding historical messages.
                if(previous==null || previous.Contains(key)) continue;
                string? id=Marshal.PtrToStringUTF8(sqlite3_column_text(statement,3));
                var data=sqlite3_column_blob(statement,4);
                int count=sqlite3_column_bytes(statement,4);
                if(data==0 || count is <=0 or >1024*1024) continue;
                var xml=new byte[count];
                Marshal.Copy(data,xml,0,count);
                if(ToastXml.Parse(id,xml) is {} notice) result.Notices.Add(notice);
            }
            if(rc!=101) Check(rc);
            return result;
        }
        finally
        {
            if(statement!=0) sqlite3_finalize(statement);
            if(db!=0) sqlite3_close(db);
            GC.KeepAlive(buffer);
        }
    }
}
