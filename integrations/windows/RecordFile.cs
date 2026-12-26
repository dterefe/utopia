using System.Text;
using System.Text.Json.Nodes;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Utopia.Folio;

internal static class RecordFile
{
    internal static readonly Dictionary<string,string> Types=new(StringComparer.OrdinalIgnoreCase){
        [".utentity"]="Entity",[".utclass"]="Class",[".utprop"]="Property"
    };
    internal static string Encode(string ext,string kb,string id,JsonNode data)=>
        new JsonObject {["format"]="utopia."+Types[ext].ToLowerInvariant(),["version"]=1,
            ["knowledgeBaseId"]=kb,["objectId"]=id,["data"]=data.DeepClone()}.ToJsonString(Json.Options)+"\n";
    internal static JsonObject Decode(string path,JsonObject record,string? kb=null,string? id=null)
    {
        var ext=Path.GetExtension(path);
        if(!Types.TryGetValue(ext,out var type)||record.Count!=5||record.Str("format")!="utopia."+type.ToLowerInvariant()||
           record["version"]?.GetValue<int>()!=1||record["data"] is not JsonObject data)throw new InvalidDataException("Unsupported Utopia format.");
        var actual=record.Id("objectId");
        var scope=record.Id("knowledgeBaseId");
        var obj=data;
        if(obj.Id()!=actual || (kb!=null&&kb!=scope)||(id!=null&&id!=actual)||
            (obj["kb_id"]!=null&&obj.Id("kb_id")!=scope))throw new InvalidDataException("Inconsistent object identity.");
        return data;
    }
    internal static string Route(string path)
    {
        if(!Path.IsPathFullyQualified(path)||path.StartsWith(@"\\")||path[1]!=':'||path.IndexOf(':',2)>=0)throw new InvalidDataException();
        using var file=File.OpenRead(path);
        if(file.Length>64*1024*1024)throw new InvalidDataException();
        var record=JsonNode.Parse(file)!.AsObject();
        Decode(path,record);
        string root="/kb/"+record.Id("knowledgeBaseId"),id=record.Id("objectId");
        return root+(Path.GetExtension(path).ToLowerInvariant() switch{
            ".utclass"=>"/ontology?kind=class&id="+id,
            ".utprop"=>"/ontology?kind=relation&id="+id,
            ".utentity"=>"/graph?entity="+id,
            _=>throw new InvalidDataException()
        });
    }
    [DllImport("shell32.dll")]static extern void SHChangeNotify(uint type,uint flags,IntPtr a,IntPtr b);
    internal static void Register()
    {
        using var root=Registry.CurrentUser.CreateSubKey(@"Software\Classes");
        foreach(var (ext,type) in Types){
            var prog="Utopia.Folio."+type;
            using var k=root.CreateSubKey(ext);
            if(k.GetValue("") is string existing && existing!="" && existing!=prog)throw new IOException("Extension already used.");
            using var p=root.CreateSubKey(prog);
            p.SetValue("","Utopia "+type);
            p.CreateSubKey("shell").SetValue("","open");
            p.CreateSubKey("DefaultIcon").SetValue("",Environment.ProcessPath+",0");
            p.CreateSubKey(@"shell\open\command").SetValue("","\""+Environment.ProcessPath+"\" --record \"%1\"");
            p.CreateSubKey(@"shell\edit").SetValue("","Edit Utopia data");
            p.CreateSubKey(@"shell\edit\command").SetValue("","\""+Path.Combine(Environment.SystemDirectory,"notepad.exe")+"\" \"%1\"");
            k.SetValue("",prog);k.SetValue("Content Type","application/json");k.SetValue("PerceivedType","text");
        }
        SHChangeNotify(0x08000000,0,IntPtr.Zero,IntPtr.Zero);
    }
}
