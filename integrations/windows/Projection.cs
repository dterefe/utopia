using System.Text;
using System.Text.Json.Nodes;

namespace Utopia.Folio;

internal sealed partial class Bridge
{
    internal const string LibraryPath = @"\Knowledge bases";
    internal const string DomainPath = @"\By domain";
    private const string Notes = "Folio notes";
    private const string Statements = "Folio statements";
    private static readonly string[] ActiveExtensions = [".url",".lnk",".scf",".library-ms",".search-ms",".website",".settingcontent-ms",".cmd",".bat",".ps1",".vbs",".js",".hta",".exe",".com",".pif",".msi",".scr",".reg",".cpl",".dll",".wsf",".jse",".vbe",".chm",".application",".appref-ms",".gadget",".theme",".diagcab",".inf",".msp",".msix"];
    private static bool SafeName(string name) =>
        !ActiveExtensions.Contains(Path.GetExtension(name),Tree.Ci) && !name.Equals("desktop.ini",StringComparison.OrdinalIgnoreCase);
    private Tree Project()
    {
        Api.Health();
        Api.Session();
        var tree=new Tree{Account=Api.Account};
        var records=tree.Add(tree.Root,"Records",Domain.View);
        var top=tree.Add(tree.Root,"Knowledge bases",Domain.Workspaces);
        var views=tree.Add(tree.Root,"By domain",Domain.View);
        var lenses=new[]{"Library","Classes","Entities","Properties"}.Select(name=>tree.Add(views,name,Domain.View)).ToArray();
        tree.Text(tree.Root,"Drive guide.txt",Guide.Drive);
        var workspaces=Api.Get("/workspaces").Rows().ToList();
        foreach (var w in workspaces)
        {
            var ws=workspaces.Count==1 ? top : tree.Add(top,w.Str("name"),Domain.Workspace,w.Id());
            ws.Workspace=w.Id();
            ws.Writable=true;
            var list=Api.Get("/workspaces/"+w.Id()+"/my-kbs")["kbs"].Rows();
            foreach (var item in list.OrderBy(x=>x["kb"]!.Id()))
            {
                var kb=item["kb"]!.AsObject();
                if (kb.Id("workspace_id")!=ws.Workspace) throw new InvalidDataException("Workspace changed.");
                string label=kb.Str("name")+(kb.Str("visibility")=="restricted"?"":" [Open]");
                var node=tree.Add(ws,label,Domain.KnowledgeBase,kb.Id());
                node.Data=kb;node.Kb=node.Id;node.Visibility=kb.Str("visibility");
                node.Writable=item.Str("my_role") is "owner" or "admin" or "editor";
                node.Editable=item.Str("my_role") is "owner" or "admin";
                tree.Kbs++;
                ProjectKb(tree,node);
                var title=workspaces.Count==1 ? node.Name : ws.Name+" · "+node.Name;
                var items=tree.Add(records,title,Domain.View,node.Id);
                items.Kb=node.Id;items.Workspace=node.Workspace;items.Visibility=node.Visibility;
                items.Writable=node.Writable;
                ProjectRecords(tree,node,items);
                tree.Libraries.Add(items.Name,[Cfg.Mount+node.Path+@"\Library",Cfg.Mount+items.Path]);
                foreach(var lens in lenses)
                {
                    var dest=tree.Nodes[Path.Combine(node.Path,lens.Name)];
                    var caption=workspaces.Count==1 ? node.Name : ws.Name+" · "+node.Name;
                    var alias=tree.Add(lens,caption,Domain.View,node.Id);
                    alias.Kb=node.Id;
                    tree.Routes.Add(alias.Path,dest);
                }
            }
        }
        foreach(var e in tree.Nodes.Values)
        {
            if (e.Id!="" && e.Dir)
                e.Index=Entry.Stable(e.Id+"|"+e.Kind+"|"+Tree.Parent(e.Path));
        }
        foreach(var route in tree.Routes)tree.Nodes[route.Key].Index=route.Value.Index;
        return tree;
    }

    private static void ProjectRecords(Tree t,Entry kb,Entry items)
    {
        IEnumerable<Entry> Rows(string folder,Domain kind)=>t.Lists[Path.Combine(kb.Path,folder)].Where(x=>x.Kind==kind);
        var summary=new JsonObject {["id"]=kb.Id,["workspace_id"]=kb.Workspace,["name"]=kb.Data.Str("name"),["visibility"]=kb.Visibility};
        var catalog=t.Text(items,"Knowledge base.json",summary.ToJsonString(Json.Options)+"\n",Domain.Catalog);
        catalog.Data=summary;catalog.Revision=summary.Version();catalog.Editable=kb.Editable;
        foreach(var e in Rows("Entities",Domain.Entity))
        {
            var data=new JsonObject {["id"]=e.Id,["kb_id"]=kb.Id,["canonical_name"]=e.Data.Str("name"),
                ["type_id"]=e.Type==""?null:e.Type,["type_label"]=e.Data?["type_label"]?.DeepClone()};
            var row=t.Text(items,Stem(e)+".utentity",RecordFile.Encode(".utentity",kb.Id,e.Id,data),Domain.EntityData);
            row.Id=e.Id;row.Type=e.Type;row.Data=data;row.Revision=data.Version();row.Editable=e.Editable;
        }
        foreach(var schema in Rows("Classes",Domain.Class).Concat(Rows("Properties",Domain.Property)))
        {
            var suffix=schema.Kind==Domain.Class?".utclass":".utprop";
            var original=t.Nodes[Path.Combine(schema.Path,"Definition"+suffix)];
            var file=t.Add(items,Stem(schema)+suffix,Domain.Definition,schema.Id,false);
            file.Size=original.Size;file.Editable=original.Editable;
            t.Files[file.Path]=original;
        }
        static string Stem(Entry e)=>e.Name.Length<=88?e.Name:e.Name[..(char.IsHighSurrogate(e.Name[87])?87:88)];
    }

    private void ProjectKb(Tree tree,Entry kb)
    {
        string prefix="/kbs/"+kb.Id;
        var library=tree.Add(kb,"Library",Domain.Library);
        var classes=tree.Add(kb,"Classes",Domain.Classes);
        var entities=tree.Add(kb,"Entities",Domain.Entities);
        var props=tree.Add(kb,"Properties",Domain.Properties);
        var sources=Api.Get(prefix+"/sources")["sources"].Rows().ToDictionary(x=>x.Id());
        var folders=new Dictionary<string,Entry>();
        foreach(var source in sources.Values.OrderBy(x=>x.Id()))
        {
            if (source.Str("kind")=="api" && source.Str("name")==Notes) continue;
            var e=tree.Add(library,source.Str("name"),Domain.Folder,source.Id());
            e.Source=source.Id();
            e.Writable=kb.Writable && source.Str("kind")=="folder";
            e.Editable=e.Writable;
            e.Data=source;
        }
        foreach(var node in tree.Lists[library.Path]) folders[node.Source]=node;
        int offset=0;
        var seen=new HashSet<string>();
        while(true)
        {
            var batch=Api.Get(prefix+"/documents?limit=200&offset="+offset);
            if(offset==0)
            {
                tree.Busy+=batch.CountOf("extracting");
                tree.Failures+=batch.CountOf("failed");
            }
            var docs=batch["docs"].Rows().ToList();
            foreach(var d in docs)
            {
                if(d.Id("kb_id")!=kb.Id || d["deleted_at"]!=null || !seen.Add(d.Id()))continue;
                string file=d.Str("filename");
                if(!SafeName(file))file+=".download";
                var src=d.Str("source_id");
                var parent=folders.GetValueOrDefault(src) ?? library;
                var entry=tree.Add(parent,file,Domain.Document,d.Id(),false);
                entry.Source=src;
                entry.Data=d;
                entry.Digest=d.Str("sha256");
                entry.Size=d["size_bytes"]!.GetValue<long>();
                if(DateTimeOffset.TryParse(d.Str("updated_at"),out var date))
                    entry.Stamp=(ulong)date.UtcDateTime.ToFileTimeUtc();
                entry.Editable=kb.Writable && d.Str("external_key").StartsWith("api:folio-",StringComparison.Ordinal)
                    && sources.TryGetValue(src,out var source) && source.Str("name")==Notes && source.Str("kind")=="api";
                entry.Load=()=>Api.Download(entry);
                if (d.Str("status") is "pending" or "processing" or "queued" or "indexing") tree.Busy++;
                tree.Docs++;
            }
            offset+=docs.Count;
            if(offset>=batch.CountOf("total")) break;
            if(docs.Count==0) {tree.Limited=true;break;}
        }

        var schema=Api.Get(prefix+"/ontology");
        var types=schema["entity_types"].Rows().OrderBy(x=>x.Id()).ToList();
        var byKey=new Dictionary<string,string>();
        var context=new Dictionary<string,(Entry properties,Entry entities,HashSet<string> lineage)>();
        var typeIndex=types.ToDictionary(x=>x.Id());
        foreach(var c in types)
        {
            var cl=tree.Add(classes,c.Str("label"),Domain.Class,c.Id());
            cl.Type=cl.Id;
            byKey[c.Str("key")]=cl.Id;
            Definition(tree,cl,c);
            var classProps=tree.Add(cl,"Properties",Domain.Properties);
            var instances=tree.Add(cl,"Entities",Domain.Entities);
            var lineage=new HashSet<string>();
            void Walk(string id)
            {
                if(lineage.Add(id) && typeIndex.TryGetValue(id,out var ancestor) && ancestor["parents"] is JsonArray parents)
                    foreach(var p in parents) if(p!=null) Walk(p.ToString());
            }
            Walk(cl.Id);
            context.Add(cl.Id,(classProps,instances,lineage));
            tree.Classes++;
        }
        foreach(var p in schema["relation_types"].Rows().OrderBy(x=>x.Id()))
        {
            Definition(tree,tree.Add(props,p.Str("label"),Domain.Property,p.Id()),p);
            if(p["domains"] is not JsonArray domains) continue;
            foreach(var ctx in context.Values)
            {
                if(!domains.Any(d=>d!=null && ctx.lineage.Contains(d.ToString()))) continue;
                Definition(tree,tree.Add(ctx.properties,p.Str("label"),Domain.Property,p.Id()),p);
            }
        }
        var graph=Api.Get(prefix+"/graph/overview?limit=1000");
        var loaded=new HashSet<string>();
        var counts=new Dictionary<string,int>();
        void Instance(JsonObject row,string type)
        {
            var id=row.Id();
            if(!loaded.Add(id))return;
            void Append(Entry parent)
            {
                var e=tree.Add(parent,row.Str("name"),Domain.Entity,id);
                e.Type=type;e.Data=row;e.Editable=kb.Writable;
                var card=tree.Add(e,"Facts.json",Domain.FactData,id,false);
                card.Load=()=>Encoding.UTF8.GetBytes(Api.Entity(prefix+"/entities/"+id).ToJsonString(Json.Options).ReplaceLineEndings("\r\n"));
                card.Size=0;card.Revision="lazy";card.Editable=e.Writable;
            }
            Append(entities);
            if (context.TryGetValue(type,out var ctx)) Append(ctx.entities);
            counts[type]=counts.GetValueOrDefault(type)+1;
            tree.Entities++;
        }
        foreach(var row in graph["nodes"].Rows().OrderBy(x=>x.Id())) Instance(row,byKey.GetValueOrDefault(row.Str("type_key"))??"");
        foreach(var c in types)
        {
            var type=c.Id();
            if (counts.GetValueOrDefault(type)>=c.CountOf("usage"))continue;
            for(int page=0;;page++)
            {
                var results=Api.Get(prefix+"/ontology/entity-types/"+type+"/entities?page="+page+"&per=100");
                var rows=results["entities"].Rows().ToList();
                foreach(var row in rows) Instance(row,type);
                if (rows.Count==0 || (page+1)*100>=results.CountOf("total")) break;
            }
        }
        if(loaded.Count<graph.CountOf("total_nodes"))
        {
            tree.Limited=true;
            tree.Text(entities,"Coverage.txt","The server caps the unclassified graph view. Open Graph for the remaining items.");
        }
    }

    private static void Definition(Tree tree,Entry e,JsonObject schema)
    {
        e.Editable=e.Writable && !schema.Flag("builtin");
        e.Data=schema;
        var record=schema.DeepClone().AsObject();
        record.Remove("usage");record.Remove("primary_parent");
        e.Revision=record.Version();
        var ext=e.Kind==Domain.Class?".utclass":".utprop";
        var file=tree.Text(e,"Definition"+ext,RecordFile.Encode(ext,e.Kb,e.Id,record),Domain.Definition);
        file.Data=record;file.Revision=e.Revision;file.Editable=e.Editable;
    }
}
