using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Utopia.Folio;

internal sealed partial class Bridge : IDisposable
{
    internal const ulong MaxFile = 99UL*1024*1024;
    internal readonly Settings Cfg;
    internal readonly Api Api;
    internal string Local=>Cfg.Local;
    internal uint Serial=>(uint)Entry.Stable(Cfg.AccountId);
    private readonly object sync=new();
    private readonly object gate=new();
    private readonly Dictionary<string,Entry> temporary=new(Tree.Ci);
    private volatile Tree current=new();
    private volatile string fault="";
    private volatile string alert="";
    private long alertUntil;
    internal Tree Current=>current;
    internal volatile bool Ready;
    internal volatile bool Paused;
    internal string Problem => fault.Length>0?fault:Environment.TickCount64<Interlocked.Read(ref alertUntil)?alert:"";
    internal event Action? Changed;
    internal event Action<string>? Warning;
    internal Bridge(Settings cfg)
    {
        Cfg=cfg; Api=new Api(cfg);
        Directory.CreateDirectory(Recovery);
        worker=new System.Threading.Timer(_=>ProcessQueue(),null,400,400);
    }
    internal static string Describe(Exception e)=> e switch
    {
        ApiFailure f => "Utopia returned HTTP "+f.Code,
        HttpRequestException or TaskCanceledException => "Utopia is not responding",
        UnauthorizedAccessException or System.Security.Cryptography.CryptographicException => "Check access and saved sign-in",
        InvalidDataException => "The request or source changed. Refresh and retry",
        _ => e.GetType().Name
    };
    internal void Error(Exception e)
    {
        alert=Describe(e);
        Interlocked.Exchange(ref alertUntil,Environment.TickCount64+25000);
    }
    internal void Disconnected(Exception e)
    {
        lock(gate)
        {
            Ready=false;
            fault=Describe(e);
            lock(sync)current=new Tree();
        }
    }
    internal void Refresh()
    {
        lock(gate)
        {
            if(Paused)return;
            try
            {
                var next=Project();
                lock(sync) current=next;
                Ready=true;fault="";
            }
            catch(Exception e)
            {
                Ready=false;fault=Describe(e);
                lock(sync) current=new Tree();
                throw;
            }
        }
        Changed?.Invoke();
    }

    private static Entry WithData(Entry e)
    {
        if(e.Revision=="lazy")
        {
            lock(e)
            {
                if(e.Revision=="lazy")
                {
                    var bytes=e.Load!();
                    e.Size=bytes.Length;e.Load=()=>bytes;e.Revision="";
                }
            }
        }
        return e;
    }
    internal Entry? Find(string path)
    {
        if(path.Length>1)path=path.TrimEnd('\\');
        Entry? e;
        lock(sync)
        {
            path=current.Resolve(path);
            e=Ready?temporary.GetValueOrDefault(path):null;
            e??=current.Nodes.GetValueOrDefault(path);
        }
        return e!=null ? WithData(e) : null;
    }
    internal Entry[] List(Entry parent)
    {
        Entry[] rows;
        lock(sync)
        {
            var names=(current.Lists.GetValueOrDefault(parent.Path)??[]).ToDictionary(n=>n.Name,Tree.Ci);
            if(Ready) foreach(var n in temporary.Values)
                if(Tree.Ci.Equals(Tree.Parent(n.Path),parent.Path)) names[n.Name]=n;
            rows=names.Values.ToArray();
        }
        foreach(var n in rows) WithData(n);
        return rows;
    }
    private void RequireCurrent(Entry e)
    {
        if(Paused||!Ready||!e.Writable)throw new UnauthorizedAccessException();
        var check=current.Nodes.GetValueOrDefault(e.Path);
        if(check==null || check.Id!=e.Id || check.Kb!=e.Kb || check.Kind!=e.Kind
            || e.Workspace!=check.Workspace || check.Visibility!=e.Visibility)
            throw new InvalidDataException("Stale target.");
        if(e.Kb!="") Guard(e);
    }
    private JsonNode Guard(Entry e)
    {
        var kb=Api.Get("/kbs/"+e.Kb);
        if(kb.Id()!=e.Kb || kb.Id("workspace_id")!=e.Workspace || kb.Str("visibility")!=e.Visibility ||
           kb.Str("my_role") is not ("owner" or "admin" or "editor")) throw new UnauthorizedAccessException();
        return kb;
    }
    internal Entry CreateRestricted(Entry parent,string name)
    {
        if (parent.Workspace=="" || name.Length>64 || name.Trim()=="" || name.EndsWith(" [Open]",StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid knowledge base name.");
        var kb=Api.Post("/workspaces/"+parent.Workspace+"/kbs",new {name,visibility="restricted",ontology_packs=Array.Empty<string>()});
        if(kb.Str("visibility")!="restricted" || kb.Id("workspace_id")!=parent.Workspace)
            throw new InvalidDataException("Visibility mismatch.");
        Refresh();
        return current.Nodes.Values.Single(n=>n.Kind==Domain.KnowledgeBase && n.Id==kb.Id());
    }
    internal Entry? Create(Entry parent,string label,bool dir)
    {
        if(!Ready||Paused||!parent.Writable||!SafeName(label))return null;
        if(!dir)
        {
            bool statement=parent.Kind==Domain.Entities && parent.Type=="" && label.EndsWith(".statement.json",StringComparison.OrdinalIgnoreCase);
            if(parent.Kind is not (Domain.Library or Domain.Folder) && !statement)return null;
            if(label.StartsWith("~")||label.StartsWith('.')||label.EndsWith(".part",StringComparison.OrdinalIgnoreCase))return null;
            return NewFile(parent,label);
        }
        if(parent.Kind is not (Domain.Workspace or Domain.Workspaces or Domain.Classes or Domain.Library or Domain.Properties))return null;
        if(IsPlaceholder(label))
        {
            var stub=new Entry(Path.Combine(parent.Path,label),Domain.Placeholder) {Kb=parent.Kb, Type=parent.Type,
                Source=parent.Source, Workspace=parent.Workspace, Visibility=parent.Visibility, Editable=true,Writable=true};
            lock(sync) temporary.Add(stub.Path,stub);
            return stub;
        }
        lock(gate)
        {
            RequireCurrent(parent);
            if (Find(Path.Combine(parent.Path,label))!=null) throw new IOException("Name occupied.");
            if(parent.Kind is Domain.Workspace or Domain.Workspaces) return CreateRestricted(parent,label);
            string baseUri="/kbs/"+parent.Kb;
            string id;
            if(parent.Kind==Domain.Library)
            {
                var added=Api.Post(baseUri+"/sources",new {name=label,kind="folder",config=new {}});
                id=added["source"]!.Id();
            }
            else
            {
                var schema=Api.Get(baseUri+"/ontology");
                if(parent.Kind==Domain.Classes)
                {
                    string key=Key(label,schema["entity_types"].Rows());
                    id=Api.Post(baseUri+"/ontology/entity-types",new {key,label,parents=Array.Empty<string>()}).Id();
                }
                else
                {
                    var domains=parent.Type==""?Array.Empty<string>():[parent.Type];
                    string key=Key(label,schema["relation_types"].Rows());
                    id=domains.Length==0
                        ? Api.Post(baseUri+"/ontology/relation-types",new {key,label,kind="relation"}).Id()
                        : Api.Post(baseUri+"/ontology/relation-types",new {key,label,kind="attribute",datatype="text",domains}).Id();
                }
            }
            Refresh();
            return current.Lists[parent.Path].Single(n=>n.Id==id);
        }
    }

    internal static bool IsPlaceholder(string s) => Regex.IsMatch(s,
        @"^(New folder|Neuer Ordner|Nouveau dossier|Nueva carpeta|Nuova cartella|Nieuwe map|新建文件夹|新しいフォルダー)( \(\d+\))?$", RegexOptions.IgnoreCase);

    internal static string Key(string label,IEnumerable<JsonObject> rows)
    {
        var normalized=Regex.Replace(label.Normalize(NormalizationForm.FormD).ToLowerInvariant(),@"\p{Mn}","");
        var stem=Regex.Replace(normalized,"[^a-z0-9]+","_").Trim('_');
        if(stem=="")stem="item_"+Json.Digest(Encoding.UTF8.GetBytes(label))[..10];
        if(stem.Length>34)stem=stem[..34];
        var used=rows.Select(n=>n.Str("key")).ToHashSet(Tree.Ci);
        var key=stem;
        for(int i=2;used.Contains(key);i++)key=stem+"_"+i;
        return key;
    }

    private JsonObject SchemaFor(Entry e)
    {
        var schema=Api.Get("/kbs/"+e.Kb+"/ontology");
        var collection=e.Kind==Domain.Class?"entity_types":"relation_types";
        var value=schema[collection].Rows().SingleOrDefault(r=>r.Id()==e.Id) ?? throw new InvalidDataException();
        value.Remove("usage");value.Remove("primary_parent");
        if(value.Flag("builtin") || value.Version()!=e.Revision)throw new InvalidDataException("Schema changed.");
        return value;
    }
    private void SaveSchema(Entry folder,JsonObject value)
    {
        string route=folder.Kind==Domain.Class?"entity-types":"relation-types";
        var baseline=SchemaFor(folder);
        if (!new[]{"id","key","builtin","kind"}.All(k=>JsonNode.DeepEquals(baseline[k],value[k])) ||
            !baseline.Select(k=>k.Key).ToHashSet().SetEquals(value.Select(k=>k.Key)) || string.IsNullOrWhiteSpace(value.Str("label")))
            throw new InvalidDataException("Keep the definition's identity and fields.");
        Api.Patch($"/kbs/{folder.Kb}/ontology/{route}/{folder.Id}",value);
    }
    internal bool Rename(Entry entry,string target)
    {
        lock(sync)target=current.Resolve(target);
        string name=Path.GetFileName(target);
        if(entry.Kind==Domain.Entity && !entry.Dir)
        {
            if(!name.EndsWith(".lnk",StringComparison.OrdinalIgnoreCase))return false;
            name=name[..^4];
            if(string.IsNullOrWhiteSpace(name)||Tree.Clean(name)!=name)return false;
        }
        if (!entry.Editable || Paused || !Ready || IsPlaceholder(name) || !SafeName(name))return false;
        if(entry.Kind==Domain.Staged) return RenamePending(entry,target);
        lock(gate)
        {
            var parent=Find(Tree.Parent(target));
            if(parent==null || !parent.Writable || parent.Kb!=entry.Kb && entry.Kind!=Domain.KnowledgeBase)return false;
            bool same=Tree.Ci.Equals(Tree.Parent(entry.Path),parent.Path);
            if(entry.Kind==Domain.Placeholder)
            {
                if(!same || Create(parent,name,true)==null)return false;
                lock(sync) temporary.Remove(entry.Path);
                return true;
            }
            if(!same && !(entry.Kind==Domain.Entity && parent.Kind==Domain.Entities && parent.Type!="" && name==entry.Name))return false;
            RequireCurrent(entry);
            if(entry.Kind is Domain.Class or Domain.Property)
            {
                var value=SchemaFor(entry);
                value["label"]=name;
                SaveSchema(entry,value);
            }
            else if(entry.Kind==Domain.Entity)
            {
                var uri=$"/kbs/{entry.Kb}/entities/{entry.Id}";
                var entity=Api.Entity(uri)["entity"]!;
                if(entity.Id()!=entry.Id || entity.Str("name")!=entry.Data.Str("name"))throw new InvalidDataException();
                var type=current.Nodes.Values.FirstOrDefault(e=>e.Kind==Domain.Class && e.Kb==entry.Kb && e.Id==entry.Type);
                if(entity.Str("type_key")!=type?.Data.Str("key") && !(entry.Type==""&&entity.Str("type_key")==""))throw new InvalidDataException();
                try
                {
                    if (same) Api.Patch(uri,new {canonical_name=name});
                    else Api.Patch(uri,new {type_id=parent.Type});
                }
                catch(ApiFailure ex) when (ex.Code==500)
                {
                    // A server-side error can occur after SQL commit. Never replay a mutation.
                    var observed=Api.Entity(uri)["entity"]!;
                    var typeKey=same ? entity.Str("type_key") : current.Nodes[Tree.Parent(parent.Path)].Data.Str("key");
                    if(observed.Id()!=entry.Id || observed.Str("type_key")!=typeKey ||
                        observed.Str("name")!=(same?name:entity.Str("name")))throw;
                }
            }
            else if(entry.Kind==Domain.KnowledgeBase)
            {
                if(Guard(entry).Str("name")!=entry.Data.Str("name")) throw new InvalidDataException();
                if(entry.Visibility!="restricted" && name.EndsWith(" [Open]")) name=name[..^7];
                if(name.Trim()==""||name.Length>64)return false;
                Api.Patch("/kbs/"+entry.Id,new {name});
            }
            else if(entry.Kind==Domain.Folder && entry.Writable)
            {
                var old=Api.Get("/kbs/"+entry.Kb+"/sources")["sources"].Rows().Single(r=>r.Id()==entry.Id);
                if(old.Str("name")!=entry.Data.Str("name")||old.Str("kind")!="folder")throw new InvalidDataException();
                Api.Patch($"/kbs/{entry.Kb}/sources/{entry.Id}",new {name});
            }
            else return false;
            Refresh();
            return true;
        }
    }
}
