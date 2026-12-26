using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Utopia.Folio;

internal sealed record Settings
{
    public required int Port {get;init;}
    public required string Drive {get;init;}
    public required string AccountFile {get;init;}
    public required string ProtectionContext {get;init;}
    public required string AccountId {get;init;}
    public required string Local {get;init;}
    public string? DefaultKb {get;init;}
    public string? Podman {get;init;}
    public string? Machine {get;init;}
    public string? Container {get;init;}
    public string? Database {get;init;}
    public bool Rc9LocalBlobs {get;init;}
    public bool StartServices {get;init;}
    public string Origin => $"http://127.0.0.1:{Port}";
    public string ApiRoot => Origin+"/api/v1";
    public string Mount => Drive.ToUpperInvariant()+":";
    public static Settings Load(string file)
    {
        var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(file), Json.Options)
            ?? throw new InvalidDataException("Missing settings.");
        if (!Regex.IsMatch(s.Drive, "^[D-Za-z]$") || s.Port is < 1024 or > 65535 ||
            !Guid.TryParse(s.AccountId,out _) || !Path.IsPathFullyQualified(s.AccountFile) ||
            !Path.IsPathFullyQualified(s.Local) || s.Local.StartsWith(@"\\") || s.AccountFile.StartsWith(@"\\") ||
            s.Local.StartsWith(s.Mount,StringComparison.OrdinalIgnoreCase) || s.AccountFile.StartsWith(s.Mount,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid local settings.");
        if (s.Podman != null && (!Path.IsPathFullyQualified(s.Podman) || s.Podman.StartsWith(@"\\")
            || !string.Equals(Path.GetFileName(s.Podman),"podman.exe",StringComparison.OrdinalIgnoreCase)
            || new[]{s.Machine, s.Container, s.Database}.Any(x=>!Regex.IsMatch(x ?? "",@"^[a-zA-Z0-9][a-zA-Z0-9_.-]*$"))))
            throw new InvalidDataException("Invalid Podman settings.");
        Directory.CreateDirectory(s.Local);
        return s;
    }
}

internal static class Json
{
    internal static readonly JsonSerializerOptions Options = new() {
        PropertyNameCaseInsensitive = true, WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    internal static string Str(this JsonNode? n,string field,string fallback="") => n?[field]?.ToString() ?? fallback;
    internal static int CountOf(this JsonNode? n,string field) => n?[field]?.GetValue<int>() ?? 0;
    internal static bool Flag(this JsonNode? n,string field) => n?[field]?.GetValue<bool>() ?? false;
    internal static IEnumerable<JsonObject> Rows(this JsonNode? n) => n is JsonArray a ? a.OfType<JsonObject>() : [];
    internal static string Id(this JsonNode n, string key = "id") =>
        Guid.TryParseExact(n.Str(key),"D",out var id) ? id.ToString() : throw new InvalidDataException("Invalid Utopia identifier.");
    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    internal static string Version(this JsonNode n) => Digest(Encoding.UTF8.GetBytes(n.ToJsonString()));
}

internal sealed class ApiFailure(int status) : Exception($"Utopia HTTP {status}")
{
    internal readonly int Code = status;
}

internal sealed class Api(Settings cfg) : IDisposable
{
    private readonly HttpClient http = new(new SocketsHttpHandler {
        AllowAutoRedirect = false, UseCookies = false, UseProxy=false, ConnectTimeout = TimeSpan.FromSeconds(2),
        MaxConnectionsPerServer = 5, PooledConnectionLifetime = TimeSpan.FromMinutes(3)
    }) { Timeout=TimeSpan.FromSeconds(25), MaxResponseContentBufferSize=112*1024*1024 };
    private readonly object auth = new();
    private string? token;
    private long accountRevision;
    private long checkedAt;
    internal string Account => cfg.AccountId;

    private HttpResponseMessage Send(string method,string path,HttpContent? data,string? bearer,int timeout=15)
    {
        if (!path.StartsWith('/') || path.StartsWith("//") || path.Contains("..") || path.Contains('\\') || path.Contains('#'))
            throw new InvalidDataException("Invalid endpoint.");
        using var request = new HttpRequestMessage(new HttpMethod(method),cfg.ApiRoot+path);
        request.Content=data;
        if (bearer!=null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer",bearer);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        var response = http.SendAsync(request,HttpCompletionOption.ResponseContentRead,cts.Token).GetAwaiter().GetResult();
        if (!response.IsSuccessStatusCode)
        {
            int code=(int)response.StatusCode;
            response.Dispose();
            throw new ApiFailure(code);
        }
        return response;
    }

    private static JsonNode Read(HttpResponseMessage r)
    {
        using (r)
        {
            if (r.StatusCode==HttpStatusCode.NoContent || r.Content.Headers.ContentLength==0) return new JsonObject();
            return JsonNode.Parse(r.Content.ReadAsStream()) ?? new JsonObject();
        }
    }
    private static StringContent JsonBody(object data) =>
        new(JsonSerializer.Serialize(data),Encoding.UTF8,"application/json");
    internal void Health()
    {
        var h=Read(Send("GET","/health",null,null,3));
        if (h.Str("name")!="utopia" || h.Str("status")!="ok") throw new InvalidDataException("Service health check failed.");
    }

    // Existing credentials are read using Windows' current-user DPAPI. No store updates,
    // command-line secrets, browser tokens, redirects, proxy requests or service logs.
    internal string Session(bool force=false)
    {
        lock(auth)
        {
            long rev=File.GetLastWriteTimeUtc(cfg.AccountFile).Ticks;
            if (!force && token!=null && rev==accountRevision && Environment.TickCount64-checkedAt<20000) return token;
            var raw=File.ReadAllBytes(cfg.AccountFile);
            if (raw.Length>65536) throw new InvalidDataException("Invalid profile.");
            byte[] clear=ProtectedData.Unprotect(raw, Encoding.UTF8.GetBytes(cfg.ProtectionContext), DataProtectionScope.CurrentUser);
            try
            {
                var store=JsonNode.Parse(clear)!;
                var profile=store["data"];
                if(store.CountOf("version")!=1 || store.Str("name")!="Utopia" || !profile.Flag("enabled")
                    || profile.Str("origin")!=cfg.ApiRoot || profile.Str("id")!=Account)
                    throw new UnauthorizedAccessException("Account is disabled or changed.");
                string? current= !force && rev==accountRevision && token!=null ? token : profile.Str("token");
                bool Verified(string? candidate)
                {
                    if (string.IsNullOrWhiteSpace(candidate)) return false;
                    JsonNode me;
                    try { me=Read(Send("GET","/auth/me",null,candidate,5)); }
                    catch(ApiFailure ex) when(ex.Code==401){return false;}
                    if(me.Id()!=Account || !Tree.Ci.Equals(me.Str("email"),profile.Str("email")))
                        throw new UnauthorizedAccessException("Utopia identity mismatch.");
                    return true;
                }
                if (!Verified(current))
                {
                    Health();
                    using var data=JsonBody(new { email=profile.Str("email"),password=profile.Str("password") });
                    current=Read(Send("POST","/auth/login",data,null)).Str("token");
                    if (!Verified(current)) throw new UnauthorizedAccessException("Reconnect Utopia.");
                }
                token=current; accountRevision=rev; checkedAt=Environment.TickCount64;
                return current;
            }
            finally { CryptographicOperations.ZeroMemory(clear); }
        }
    }
    internal JsonNode Get(string path)
    {
        string bearer=Session();
        try { return Read(Send("GET",path,null,bearer)); }
        catch(ApiFailure ex) when(ex.Code==401)
        {
            lock(auth) { if (bearer==token) token=null; }
            return Read(Send("GET",path,null,Session(true)));
        }
    }

    // Supplying the current record time avoids a prepared-statement arity collision
    // between entity_node and update_entity in rc9.
    internal JsonNode Entity(string path) => Get(path+"?as_of="+DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.ffffff'Z'",System.Globalization.CultureInfo.InvariantCulture));

    internal JsonNode Post(string path, object payload,string? sourceToken=null)
        => Read(Send("POST",path,JsonBody(payload),sourceToken ?? Session(),24));
    internal JsonNode Patch(string path, object payload)
        => Read(Send("PATCH",path,JsonBody(payload),Session(),20));

    internal JsonNode Upload(string kb,string? folder,string file,byte[] content)
    {
        var mime = Path.GetExtension(file).ToLowerInvariant() switch {
            ".txt" => "text/plain", ".md" => "text/markdown", ".csv" => "text/csv", ".json" => "application/json",
            ".pdf" => "application/pdf", ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
            ".html" => "text/html", ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".wav" => "audio/wav", ".mp3" => "audio/mpeg", _ => "application/octet-stream"
        };
        var body = new MultipartFormDataContent();
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new MediaTypeHeaderValue(mime);
        // Keep the UTF-8 filename literal. Multipart encoders that use encoded-words lose it in axum.
        part.Headers.TryAddWithoutValidation("Content-Disposition","form-data; name=\"file\"; filename=\""+file+"\"");
        body.HeaderEncodingSelector = (_,_)=>Encoding.UTF8;
        body.Add(part);
        var uri="/kbs/"+kb+"/documents"+(string.IsNullOrEmpty(folder)?"":"?source="+folder);
        return Read(Send("POST",uri,body,Session(),24));
    }

    internal byte[] Download(Entry document)
    {
        if (document.Size>(long)Bridge.MaxFile || document.Size<0) throw new InvalidDataException("File exceeds the drive limit.");
        byte[] bytes;
        var prefix="/documents/"+document.Id;
        try
        {
            using var r=Send("GET",prefix+"/content",null,Session(),22);
            bytes=r.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
        }
        catch(ApiFailure ex) when(ex.Code==500 && cfg.Rc9LocalBlobs && cfg.Podman!=null)
        {
            // rc9 multipart uploads can lack a first version. Only a live, authorized
            // document with an empty ledger may use the local content-addressed store.
            if (Get(prefix+"/versions")["versions"] is not JsonArray {Count:0}) throw;
            void Confirm()
            {
                var d=Get(prefix)["document"] ?? throw new InvalidDataException();
                if (d.Id()!=document.Id || d.Id("kb_id")!=document.Kb || d["deleted_at"]!=null || d["purged_at"]!=null ||
                    d.Str("sha256")!=document.Digest || d["size_bytes"]!.GetValue<long>()!=document.Size ||
                    !Regex.IsMatch(document.Digest,@"\A[0-9a-f]{64}\z"))
                    throw new UnauthorizedAccessException("Original changed or is unavailable.");
            }
            Confirm();
            bytes=Podman.Blob(cfg,document.Digest,document.Size);
            Confirm();
        }
        if (bytes.LongLength!=document.Size || Json.Digest(bytes)!=document.Digest)
            throw new InvalidDataException("Original changed. Refresh the drive.");
        return bytes;
    }
    public void Dispose() => http.Dispose();
}
