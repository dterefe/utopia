using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace Utopia.Folio;

internal sealed partial class Tray
{
    internal const string ShellId="{B9CE78AE-609B-4A77-85DD-63254595BC32}";
    static string CleanField(string s)=>s.Replace('\t',' ').Replace('\r',' ').Replace('\n',' ').Replace('\0',' ');
    // Stable keys belong to the server. No user-supplied path, URI or command is executed.
    private string ShellRequest(string request)
    {
        if(!b.Ready||paused||quitting)return "";
        var tree=b.Current;
        var args=request.Split('\t');
        var rows=new StringBuilder();
        var seen=new HashSet<string>();
        foreach(var kb in tree.Nodes.Values.Where(x=>x.Kind==Domain.KnowledgeBase))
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
            var row=string.Join('\t',token,entry.Editable?"1":"0",caption,kind,CleanField(kb.Name),CleanField(detail));
            if(args.Length==1&&args[0]=="list"){rows.AppendLine(row);continue;}
            if(args.Length<2||args[1]!=token)continue;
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
        return rows.ToString();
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
