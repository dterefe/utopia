using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Utopia.Folio;

// Close is not an API commit. Hold the user’s only new bytes on their own disk until
// the server acknowledges the exact target and the projection has been refreshed.
internal sealed partial class Bridge
{
    private sealed class Draft(Entry file, Entry? original, string directory, FileStream stream)
    {
        internal readonly Entry File = file;
        internal readonly Entry? Original = original;
        internal readonly string Dir=directory;
        internal readonly FileStream Stream=stream;
        internal int Writers;
        internal bool Sending;
        internal long Due=long.MaxValue;
    }
    private readonly Dictionary<string,Draft> pending=new(Tree.Ci);
    private readonly System.Threading.Timer worker;
    private int processing;
    internal string Recovery=>Path.Combine(Cfg.Local,"Recovery");
    internal int Pending { get {lock(sync)return pending.Count;} }
    internal int Held { get {lock(sync)return Math.Max(0,Directory.GetDirectories(Recovery).Length-pending.Count);} }
    internal bool InFlight=>Volatile.Read(ref processing)!=0;
    private static Entry ForDraft(Entry e) => new(e.Path, Domain.Staged,false) {
        Kb=e.Kb, Type=e.Type, Workspace=e.Workspace, Visibility=e.Visibility,
        Id=e.Id, Source=e.Source, Writable=true, Editable=true, Stamp=e.Stamp, Index=e.Index
    };
    private static void Record(Draft d)
    {
        File.WriteAllText(Path.Combine(d.Dir,"target.json"),JsonSerializer.Serialize(new {
            target=d.File.Path, kb=d.File.Kb, source=d.File.Source, item=d.Original?.Id,
            revision=d.Original?.Revision, originalHash=d.Original?.Digest, saved=DateTime.UtcNow
        },Json.Options));
    }
    private Draft Begin(Entry file,Entry? original)
    {
        string dir=Path.Combine(Recovery,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var stream=new FileStream(Path.Combine(dir,"content.bin"),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.Read);
        var draft=new Draft(file,original,dir,stream);
        Record(draft);
        pending.Add(file.Path,draft);
        temporary[file.Path]=file;
        return draft;
    }
    private Entry NewFile(Entry parent,string name)
    {
        lock(sync)
        {
            var e=new Entry(Path.Combine(parent.Path,name),Domain.Staged,false){ Kb=parent.Kb, Type=parent.Type,
                Source=parent.Source, Workspace=parent.Workspace,Visibility=parent.Visibility,Writable=true,Editable=true };
            if(temporary.ContainsKey(e.Path)||current.Nodes.ContainsKey(e.Path)) throw new IOException("Occupied.");
            return Begin(e,null).File;
        }
    }

    private Draft StartWriting(Drive.Handle h,bool truncate)
    {
        var e=h.Item;
        if(!e.Editable || !Ready || Paused || h.Closed)throw new UnauthorizedAccessException();
        if(!pending.TryGetValue(e.Path,out var d))
        {
            if(e.Kind is not (Domain.Document or Domain.Definition or Domain.Catalog or Domain.EntityData or Domain.FactData))throw new UnauthorizedAccessException();
            var active=current.Nodes.GetValueOrDefault(e.Path);
            if(active==null || active.Id!=e.Id || (e.Kind!=Domain.FactData && active.Revision!=e.Revision) || active.Digest!=e.Digest)
                throw new InvalidDataException("Stale open.");
            var initial=truncate?null:(h.Bytes ?? e.Load!());
            d=Begin(ForDraft(e),e);
            if(initial!=null) d.Stream.Write(initial);
        }
        if(d.Sending || (d.Original?.Id??d.File.Id)!=e.Id || (!h.Writing && d.Writers!=0))
            throw new UnauthorizedAccessException("Writer busy.");
        if(!h.Writing){h.Writing=true;d.Writers++;}
        d.Due=long.MaxValue;
        return d;
    }
    private static void Updated(Drive.Handle h,Draft d)
    {
        d.File.Size=h.Item.Size=d.Stream.Length;
        d.File.Stamp=h.Item.Stamp=(ulong)DateTime.UtcNow.ToFileTimeUtc();
        h.Bytes=null;
    }
    internal void Resize(Drive.Handle h,long size)
    {
        lock(sync)
        {
            var d=StartWriting(h,size==0);
            d.Stream.SetLength(size);
            Updated(h,d);
        }
    }
    internal void Write(Drive.Handle h,IntPtr data,long offset,int length)
    {
        lock(sync)
        {
            var d=StartWriting(h,false);
            var b=System.Buffers.ArrayPool<byte>.Shared.Rent(length);
            try
            {
                Marshal.Copy(data,b,0,length);
                d.Stream.Position=offset;
                d.Stream.Write(b,0,length);
                Updated(h,d);
            }
            finally{System.Buffers.ArrayPool<byte>.Shared.Return(b,true);}
        }
    }
    internal void Flush(Drive.Handle h)
    {
        lock(sync) if(pending.TryGetValue(h.Item.Path,out var d))d.Stream.Flush(true);
    }
    internal uint Read(Drive.Handle h,IntPtr data,ulong offset,uint length)
    {
        if(!Ready||Paused)throw new UnauthorizedAccessException();
        var e=h.Item;
        lock(sync)
        {
            if(pending.TryGetValue(e.Path,out var d) && d.File.Id==e.Id)
            {
                var count=(int)Math.Min(length,Math.Max(0,d.Stream.Length-(long)offset));
                if(count==0)return 0;
                var b=System.Buffers.ArrayPool<byte>.Shared.Rent(count);
                try
                {
                    d.Stream.Position=(long)offset;
                    int got=d.Stream.Read(b,0,count);
                    Marshal.Copy(b,0,data,got);return (uint)got;
                }
                finally{System.Buffers.ArrayPool<byte>.Shared.Return(b,true);}
            }
        }
        lock(h)
        {
            if(h.Bytes==null)
            {
                var active=current.Nodes.GetValueOrDefault(e.Path);
                if (active==null || (e.Id!=""&&active.Id!=e.Id))throw new FileNotFoundException();
                h.Bytes=e.Load!=null ? e.Load() : active.Load!();
            }
            var count=(int)Math.Min(length,Math.Max(0,h.Bytes.LongLength-(long)offset));
            if(count>0)Marshal.Copy(h.Bytes,(int)offset,data,count);
            return (uint)count;
        }
    }
    internal bool Discardable(Entry e)
    {
        lock(sync) return e.Kind==Domain.Placeholder || (e.Kind==Domain.Staged &&
            pending.TryGetValue(e.Path,out var d)&&d.Original==null&&!d.Sending);
    }
    internal void End(Drive.Handle h,bool deleted)
    {
        lock(sync)
        {
            if(h.Closed)return;
            h.Closed=true;
            var e=h.Item;
            if(deleted&&e.Kind==Domain.Placeholder)temporary.Remove(e.Path);
            if(!pending.TryGetValue(e.Path,out var d))return;
            if(h.Writing)
            {
                d.Stream.Flush(true);
                d.Writers--;
                d.Due=Environment.TickCount64+800;
            }
            if(deleted&&Discardable(e)&&d.Writers==0) Release(d,true);
        }
    }
    private bool RenamePending(Entry e,string target)
    {
        lock(sync)
        {
            if(!pending.TryGetValue(e.Path,out var d)||d.Sending||d.Original!=null
                || !Tree.Ci.Equals(Tree.Parent(e.Path),Tree.Parent(target)))return false;
            pending.Remove(e.Path);temporary.Remove(e.Path);
            e.Path=target;
            pending.Add(e.Path,d);temporary.Add(e.Path,e);
            Record(d);
            return true;
        }
    }
    private void Release(Draft d,bool success)
    {
        d.Stream.Dispose();
        pending.Remove(d.File.Path);
        temporary.Remove(d.File.Path);
        if(success)
        {
            File.Delete(Path.Combine(d.Dir,"content.bin"));
            File.Delete(Path.Combine(d.Dir,"target.json"));
            Directory.Delete(d.Dir);
        }
    }
    private void ProcessQueue()
    {
        if(Paused || !Ready || Interlocked.Exchange(ref processing,1)!=0)return;
        try
        {
            Draft? d;
            lock(sync)
            {
                d=pending.Values.FirstOrDefault(x=>!x.Sending&&x.Writers==0&&x.Due<=Environment.TickCount64
                    && (x.File.Size>0||x.Original!=null));
                if(d==null)return;
                d.Sending=true;
            }
            bool ok=false;
            try
            {
                lock(gate)
                {
                    if(!Ready||Paused)throw new UnauthorizedAccessException();
                    byte[] bytes;
                    lock(sync)
                    {
                        bytes=new byte[checked((int)d.Stream.Length)];
                        d.Stream.Position=0;
                        d.Stream.ReadExactly(bytes);
                    }
                    if(bytes.Length==0)throw new InvalidDataException("Empty content.");
                    Commit(d,bytes);
                    Refresh();
                    ok=true;
                }
            }
            catch(Exception e)
            {
                Error(e);
                try{File.WriteAllText(Path.Combine(d.Dir,"notice.txt"),Describe(e)+". Check Utopia before retrying. Your bytes are in content.bin.");}catch{}
            }
            finally
            {
                lock(sync)Release(d,ok);
                if(!ok)Warning?.Invoke("Write not confirmed. Open Recovery before retrying.");
                Changed?.Invoke();
            }
        }
        catch(Exception e){Error(e);}
        finally{Volatile.Write(ref processing,0);}
    }

    private (string id,string token) Source(Entry e,string name,string kind)
    {
        string root="/kbs/"+e.Kb+"/sources";
        var match=Api.Get(root)["sources"].Rows().Where(s=>s.Str("name")==name && s.Str("kind")==kind).ToList();
        if(match.Count>1)throw new InvalidDataException("Ambiguous source.");
        if(match.Count==1)
        {
            var id=match[0].Id();
            if(e.Source!=""&&e.Source!=id)throw new InvalidDataException();
            var token=Api.Get(root+"/"+id+"/token").Str("ingest_token");
            if(token=="")throw new UnauthorizedAccessException();
            return (id,token);
        }
        if(e.Source!="")throw new InvalidDataException();
        var created=Api.Post(root,new {name,kind,config=new {}});
        string key=created.Str("ingest_token");
        if(key=="")throw new UnauthorizedAccessException();
        return (created["source"]!.Id(),key);
    }

    private void Commit(Draft d,byte[] bytes)
    {
        var f=d.File;
        Guard(f);
        var original=d.Original;
        var parent=current.Nodes.GetValueOrDefault(Tree.Parent(f.Path))??throw new InvalidDataException();
        if(parent.Kb!=f.Kb || !parent.Writable)throw new UnauthorizedAccessException();
        if(original?.Kind is Domain.EntityData or Domain.Catalog or Domain.FactData)
        {
            if(!original.Editable || current.Nodes.GetValueOrDefault(f.Path)?.Id!=original.Id)
                throw new InvalidDataException("Stale record.");
            var value=JsonNode.Parse(Decode(bytes).TrimStart('\uFEFF'))!.AsObject();
            var before=original.Data??JsonNode.Parse(original.Load!())!.AsObject();
            if(original.Kind==Domain.EntityData)value=RecordFile.Decode(f.Path,value,f.Kb,original.Id);
            if(JsonNode.DeepEquals(before,value))return;
            ApplyEdit(original,before,value);
            return;
        }
        if(original?.Kind==Domain.Definition)
        {
            if(parent.Id!=original.Id||parent.Revision!=original.Revision)throw new InvalidDataException();
            var value=JsonNode.Parse(Decode(bytes).TrimStart('\uFEFF'))!.AsObject();
            value=RecordFile.Decode(f.Path,value,f.Kb,original.Id);
            if (!JsonNode.DeepEquals(original.Data,value)) SaveSchema(parent,value);
            return;
        }
        if(original==null && current.Nodes.ContainsKey(f.Path)) throw new InvalidDataException("New item now exists.");
        if(parent.Kind==Domain.Entities)
        {
            if(bytes.Length>65536)throw new InvalidDataException();
            var statement=JsonNode.Parse(Decode(bytes).TrimStart('\uFEFF'))!.AsObject();
            if(statement.Flag("deleted") || statement["s"] is not JsonArray {Count:>0} || statement["e"] is not JsonArray)
                throw new InvalidDataException("Missing evidence.");
            statement["external_id"]="folio-"+Path.GetFileName(d.Dir);
            var source=Source(f,Statements,"statements");
            Api.Post("/sources/"+source.id+"/statements",statement,source.token);
            return;
        }
        if (parent.Kind is not (Domain.Library or Domain.Folder))throw new InvalidDataException();
        string sha=Json.Digest(bytes);
        if(original!=null)
        {
            var doc=Api.Get("/documents/"+original.Id)["document"]!;
            if(doc.Id("kb_id")!=original.Kb || doc.Str("sha256")!=original.Digest || doc.Str("source_id")!=original.Source
                || doc["deleted_at"]!=null || doc.Str("external_key")!=original.Data.Str("external_key"))throw new InvalidDataException();
            if(sha==original.Digest)return;
        }
        bool newNote=parent.Kind==Domain.Library && bytes.Length<=1024*1024 &&
            Path.GetExtension(f.Name).ToLowerInvariant() is ".txt" or ".md";
        string? text=null;
        if(newNote||original!=null)
        {
            try{text=Decode(bytes);}
            catch(DecoderFallbackException)when(original==null){}
            if(string.IsNullOrWhiteSpace(text) || (text!=null && JsonSerializer.SerializeToUtf8Bytes(text).Length>1900000))text=null;
        }
        if(text!=null)
        {
            var s=Source(f,Notes,"api");
            var external=original==null ? "folio-"+Path.GetFileName(d.Dir) : original.Data.Str("external_key")[4..];
            var result=Api.Post("/sources/"+s.id+"/ingest",new {external_id=external,filename=original?.Data.Str("filename")??f.Name,content=text},s.token);
            if(result.Str("action") is not ("created" or "updated"))throw new InvalidDataException("Note not confirmed.");
            var saved=Api.Get("/kbs/"+f.Kb+"/documents?source="+s.id+"&limit=200&q="+Uri.EscapeDataString(f.Name))
                ["docs"].Rows().SingleOrDefault(x=>x.Str("external_key")=="api:"+external);
            if(saved==null || saved.Str("sha256")!=sha || original!=null&&saved.Id()!=original.Id)
                throw new InvalidDataException("Note identity changed.");
        }
        else
        {
            if(original!=null || f.Source!=parent.Source)throw new InvalidDataException("Original not replaceable.");
            var result=Api.Upload(f.Kb,f.Source,f.Name,bytes);
            var doc=result["created"].Rows().SingleOrDefault();
            if(doc==null || doc.Str("sha256")!=sha || doc.Id("kb_id")!=f.Kb || doc.Str("filename")!=f.Name)
                throw new InvalidDataException("Upload not confirmed.");
        }
    }
    private static string Decode(byte[] b)=>new UTF8Encoding(false,true).GetString(b);

    public void Dispose()
    {
        Paused=true;
        worker.Dispose();
        lock(gate)
        lock(sync)
        {
            foreach(var d in pending.Values)d.Stream.Dispose();
            pending.Clear();
            Api.Dispose();
        }
    }
}
