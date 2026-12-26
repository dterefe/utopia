using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace Utopia.Folio;

internal sealed partial class Tray
{
    internal const string ShellId="{B9CE78AE-609B-4A77-85DD-63254595BC33}";
    static string CleanField(string s)=>s.Replace('\t',' ').Replace('\r',' ').Replace('\n',' ').Replace('\0',' ');
    // Stable keys belong to the server. No user-supplied path, URI or command is executed.
    private string ShellRequest(string request)
    {
        if(!b.Ready||paused||quitting)return "";
        var tree=b.Current;
        var args=request.Split('\t');
        var rows=new StringBuilder();
        bool browsing=args[0]=="browse";
        var scope=args.Length==2?args[1].Split('/'):Array.Empty<string>();
        static string[] Ids(Entry e,string field)=>e.Data?[field] is JsonArray a?a.Select(x=>x?.ToString()??"").ToArray():[];
        foreach(var kb in tree.Nodes.Values.Where(x=>x.Kind==Domain.KnowledgeBase))
        {
            if(browsing && args.Length>1 && (scope.Length!=3||scope[0]!=kb.Id))continue;
            List<Entry> Section(string section)=>tree.Lists[Path.Combine(kb.Path,section)].ToList();
            var classes=Section("Classes").Where(x=>x.Kind==Domain.Class).ToDictionary(x=>x.Id);
            var lineage=new HashSet<string>();
            void Visit(string id){
                if(classes.TryGetValue(id,out var c)&&lineage.Add(id))
                    foreach(var ancestor in Ids(c,"parents"))Visit(ancestor);
            }
            if(browsing&&scope.Length==3&&scope[1]=="Class"){
                Visit(scope[2]);if(lineage.Count==0)continue;
            }
            string Names(string[] ids)=>ids.Length==0?"Any class":string.Join(", ",ids.Select(id=>classes.TryGetValue(id,out var c)?c.Data.Str("label"):id));
        var seen=new HashSet<string>();
        foreach(var entry in new[]{"Classes","Properties","Entities"}.SelectMany(section=>tree.Lists[Path.Combine(kb.Path,section)]).Prepend(kb))
        {
            if(entry.Kind is not (Domain.KnowledgeBase or Domain.Entity or Domain.Property or Domain.Class))continue;
            var kind=entry==kb?"Knowledge base":entry.Kind.ToString();
            var token=kb.Id+"/"+kind+"/"+entry.Id;
            if(!seen.Add(token))continue;
            string label=entry.Data.Str(entry.Kind is Domain.Entity or Domain.KnowledgeBase?"name":"label");
            var caption=CleanField(label);
            var detail=entry.Kind switch{
                Domain.KnowledgeBase=>kb.Visibility,
                Domain.Entity=>entry.Data.Str("type_label"),
                Domain.Property=>entry.Data.Str("datatype",entry.Data.Str("kind")),
                _=>entry.Data.Str("description")
            };
            if(entry.Kind==Domain.Property){
                var domains=Ids(entry,"domains");
                var ranges=Ids(entry,"ranges");
                bool attr=entry.Data.Str("kind")=="attribute";
                kind=attr?"Attribute":"Relation";
                detail=Names(domains)+" → "+(attr?entry.Data.Str("datatype","literal"):Names(ranges));
                if(lineage.Count>0){
                    var source=domains.Length==0||domains.Any(lineage.Contains);
                    var target=!attr&&(ranges.Length==0||ranges.Any(lineage.Contains));
                    if(!source&&!target)continue;
                    detail=(attr?"":source&&target?"In and out · ":source?"Outgoing · ":"Incoming · ")+detail;
                }
            }
            if(browsing){
                bool show=args.Length==1?entry==kb:lineage.Count==0?entry.Kind switch{
                    Domain.Class=>!Ids(entry,"parents").Any(classes.ContainsKey),
                    Domain.Entity=>!classes.ContainsKey(entry.Type??""),
                    Domain.Property=>Ids(entry,"domains").Length==0||!Ids(entry,"domains").Any(classes.ContainsKey),
                    _=>false
                }:entry.Kind switch{
                    Domain.Class=>!lineage.Contains(entry.Id)&&Ids(entry,"parents").Contains(scope[2]),
                    Domain.Entity=>entry.Type==scope[2],
                    Domain.Property=>true,
                    _=>false
                };
                if(!show)continue;
            }
            var row=string.Join('\t',token,entry.Editable?"1":"0",caption,kind,CleanField(kb.Name),CleanField(detail));
            if(browsing||args.Length==1&&args[0]=="list"){rows.AppendLine(row);continue;}
            if(args.Length<2||args[1]!=token)continue;
            if(args.Length==2&&args[0]=="properties"&&entry.Kind==Domain.Entity){
                Dispatch(()=>InspectEntity(kb.Id,entry.Id));return "OK";
            }
            if(args.Length==2&&args[0]=="open"){
                if(entry==kb){
                    var shelf=Library.Shelf(cfg);
                    var path=tree.Libraries.FirstOrDefault(x=>x.Value[0]==cfg.Mount+entry.Path+@"\Library").Key;
                    if(path==null)return "";
                    Dispatch(()=>Program.OpenFolder(Path.Combine(shelf,path+".library-ms")));return "OK";
                }
                var url="/kb/"+kb.Id+(entry.Kind switch {
                    Domain.Entity=>"/graph?entity="+entry.Id,
                    Domain.Class=>"/ontology?kind=class&id="+entry.Id,
                    _=>"/ontology?kind=relation&id="+entry.Id
                });
                Dispatch(()=>Open(url));return "OK";
            }
            if(args.Length==4&&args[0]=="rename"&&args[2]==caption&&entry.Editable){
                var name=args[3];
                if(name.Length is 0 or >112||name!=Tree.Clean(name)||name.Any(char.IsControl))return "";
                if(name==label)return row;
                if(entry==kb && name.EndsWith(" [Open]",StringComparison.OrdinalIgnoreCase))return "";
                var target=Path.Combine(Tree.Parent(entry.Path),name);
                if(tree.Nodes.TryGetValue(target,out var old)&&old!=entry)return "";
                if(!b.Rename(entry,target))return "";
                return string.Join('\t',token,"1",name,kind,CleanField(kb.Name),CleanField(detail));
            }
        }
        }
        return rows.ToString();
    }
    private void InspectEntity(string kb,string initial)
    {
        var dialog=new Form{Width=790,Height=510,StartPosition=FormStartPosition.CenterScreen};
        var bar=new FlowLayoutPanel{Dock=DockStyle.Top,AutoSize=true};
        var list=new ListView{Dock=DockStyle.Fill,View=View.Details,FullRowSelect=true,MultiSelect=false};
        foreach(var title in new[]{"Property","Direction","Value or entity","Valid from","Valid to","Qualifiers"})
            list.Columns.Add(title,title=="Value or entity"?195:120);
        var history=new Stack<string>();
        var current=initial;
        int sequence=0;
        var back=new Button{Text="&Back",AutoSize=true};
        var edit=new Button{Text="&Edit in Utopia",AutoSize=true};
        var refresh=new Button{Text="&Refresh",AutoSize=true};
        bar.Controls.AddRange([back,edit,refresh]);
        dialog.Controls.Add(list);dialog.Controls.Add(bar);
        async void ShowDetails(string id){
            int version=++sequence;
            current=id;back.Enabled=history.Count>0;
            list.Items.Clear();dialog.Text="Loading entity…";
            try{
                var data=await Task.Run(()=>b.Api.Entity("/kbs/"+kb+"/entities/"+id));
                if(dialog.IsDisposed||version!=sequence)return;
                dialog.Text=data["entity"].Str("name")+" — Properties";
                foreach(var f in data["facts"].Rows()){
                    var obj=f["object_value"];
                    var target=f.Str("other_id");
                    var value=target.Length>0?f.Str("other_name",target):
                        obj is JsonObject o?(o["value"]??o["summary"]??o).ToString():obj?.ToString()??"";
                    var item=new ListViewItem(new[]{f.Str("predicate_label",f.Str("predicate_key",f.Str("said_as"))),
                        target.Length==0?"":f.Str("direction")=="in"?"← Incoming":"→ Outgoing",
                        value,f.Str("valid_from"),f.Str("valid_to"),f["qualifiers"]?.ToJsonString()??""});
                    if(Guid.TryParse(target,out _))item.Tag=target;
                    list.Items.Add(item);
                }
                if(list.Items.Count==0)dialog.Text+=" (no values)";
            }catch{if(!dialog.IsDisposed&&version==sequence)dialog.Text="Entity unavailable — Refresh to retry";}
        }
        edit.Click+=(_,_)=>Open("/kb/"+kb+"/graph?entity="+current);
        refresh.Click+=(_,_)=>ShowDetails(current);
        back.Click+=(_,_)=>{if(history.TryPop(out var previous))ShowDetails(previous);};
        list.ItemActivate+=(_,_)=>{
            if(list.SelectedItems.Count==1&&list.SelectedItems[0].Tag is string next){
                history.Push(current);ShowDetails(next);
            }else edit.PerformClick();
        };
        dialog.Shown+=(_,_)=>ShowDetails(initial);
        dialog.Show();
    }
    private async Task ServeShell()
    {
        while(!stop.IsCancellationRequested)
        {
            try{
                using var server=new NamedPipeServerStream("Folio.Shell."+Environment.ProcessId,
                    PipeDirection.InOut,4,PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                timeout.CancelAfter(5000);
                var size=new byte[4];
                await server.ReadExactlyAsync(size,timeout.Token);
                int n=BitConverter.ToInt32(size);
                if(n is <2 or >4096 || n%2!=0)continue;
                var data=new byte[n];
                await server.ReadExactlyAsync(data,timeout.Token);
                string msg=Encoding.Unicode.GetString(data);
                string reply=ShellRequest(msg);
                var bytes=Encoding.Unicode.GetBytes(reply);
                await server.WriteAsync(BitConverter.GetBytes(bytes.Length),stop.Token);
                await server.WriteAsync(bytes,stop.Token);
            }catch(OperationCanceledException)when(stop.IsCancellationRequested){return;}
            catch{if(!stop.IsCancellationRequested)await Task.Delay(150).ConfigureAwait(false);}
        }
    }
}
