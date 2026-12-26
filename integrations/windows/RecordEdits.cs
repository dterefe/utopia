using System.Text.Json.Nodes;

namespace Utopia.Folio;

internal sealed partial class Bridge
{
    internal static readonly string[] IntervalFields=["valid_from","valid_from_precision","valid_to","valid_to_precision"];

    internal static void AllowOnly(JsonObject before,JsonObject after,params string[] editable)
    {
        if(before.Count!=after.Count || before.Any(p=>!after.ContainsKey(p.Key) ||
            (!editable.Contains(p.Key) && !JsonNode.DeepEquals(p.Value,after[p.Key]))))
            throw new InvalidDataException("Identity, evidence or derived values changed.");
    }

    internal static (string Id,JsonObject Patch) IntervalEdit(JsonObject before,JsonObject after)
    {
        AllowOnly(before,after,"facts");
        var facts=before["facts"]!.AsArray();
        var changes=after["facts"]!.AsArray();
        if(facts.Count!=changes.Count)throw new InvalidDataException("Changed fact count.");
        string? id=null;
        var payload=new JsonObject();
        for(int i=0;i<facts.Count;i++){
            if(JsonNode.DeepEquals(facts[i],changes[i]))continue;
            if(id!=null)throw new InvalidDataException("Correct one fact per save.");
            var row=changes[i]!.AsObject();
            AllowOnly(facts[i]!.AsObject(),row,IntervalFields);
            id=row.Id();
            foreach(var k in IntervalFields)payload[k]=row[k]?.DeepClone();
        }
        if(id==null)throw new InvalidDataException("No fact selected.");
        DateTimeOffset? Edge(string field){
            var precision=payload[field+"_precision"]?.GetValue<string>();
            if(payload[field]==null && (precision==null||field=="valid_to"&&precision=="unknown"))return null;
            if(precision is not ("year" or "month" or "day" or "hour" or "minute" or "second")||
                payload[field] is not JsonValue v||!DateTimeOffset.TryParse(v.GetValue<string>(),out var date))
                throw new InvalidDataException("Invalid time or precision.");
            return date;
        }
        if(Edge("valid_from")>Edge("valid_to"))throw new InvalidDataException("Inverted interval.");
        return (id,payload);
    }

    private void ApplyEdit(Entry record,JsonObject before,JsonObject after)
    {
        string kb="/kbs/"+record.Kb;
        var access=Guard(record);
        if(record.Kind==Domain.Catalog){
            AllowOnly(before,after,"name");
            string title=after["name"]!.GetValue<string>();
            if(access.Str("my_role") is not ("owner" or "admin")||access.Str("name")!=before.Str("name")||
                title.Trim()!=title||title.Length is 0 or >64)throw new InvalidDataException("Invalid or stale name.");
            Api.Patch(kb,new {name=title});
            return;
        }
        string uri=kb+"/entities/"+record.Id;
        var latest=Api.Entity(uri);
        if(latest["entity"]!.Id()!=record.Id)throw new InvalidDataException("Wrong entity.");
        if(record.Kind==Domain.FactData){
            var (id,patch)=IntervalEdit(before,after);
            var prior=before["facts"].Rows().Single(x=>x.Id()==id);
            var live=latest["facts"].Rows().Single(x=>x.Id()==id);
            if(!JsonNode.DeepEquals(prior,live))throw new InvalidDataException("Fact changed.");
            var response=Api.Patch(kb+"/facts/"+id,patch);
            if(!response.Flag("ok"))throw new InvalidDataException("Correction not acknowledged.");
            return;
        }
        AllowOnly(before,after,"canonical_name","type_id");
        var original=before.Str("canonical_name");
        var name=after["canonical_name"]!.GetValue<string>();
        var type=after["type_id"]?.GetValue<string>()??"";
        var classes=current.Nodes.Values.Where(x=>x.Kb==record.Kb&&x.Kind==Domain.Class).ToList();
        string KeyFor(string id)=>id==""?"":classes.Single(x=>x.Id==id).Data.Str("key");
        var entity=latest["entity"]!;
        if(entity.Str("name")!=original||entity.Str("type_key")!=KeyFor(record.Type)||string.IsNullOrWhiteSpace(name))
            throw new InvalidDataException("Invalid or stale entity.");
        var payload=new JsonObject();
        if(name!=original)payload["canonical_name"]=name;
        if(!JsonNode.DeepEquals(before["type_id"],after["type_id"])){
            if(type=="")throw new InvalidDataException("Select an existing class.");
            _=KeyFor(type);
            payload["type_id"]=type;
        }
        try{Api.Patch(uri,payload);}
        catch(ApiFailure ex) when(ex.Code==500){
            var check=Api.Entity(uri)["entity"]!;
            if(check.Id()!=record.Id||check.Str("name")!=name||check.Str("type_key")!=KeyFor(type))throw;
        }
    }
}
