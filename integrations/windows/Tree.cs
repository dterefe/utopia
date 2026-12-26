using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using FI = Fsp.Interop.FileInfo;

namespace Utopia.Folio;

// Projection entries have navigation paths. Writes use the independent Utopia IDs.
internal enum Domain { Root, View, Workspaces, Workspace, KnowledgeBase, Library, Folder, Classes, Class,
    Properties, Property, Entities, Entity, Document, Definition, Report, Shortcut, Placeholder, Staged }

internal sealed class Entry
{
    internal string Path;
    internal string Name => System.IO.Path.GetFileName(Path);
    internal readonly Domain Kind;
    internal readonly bool Dir;
    internal string Id = "", Kb = "", Workspace = "", Type = "", Source = "", Digest = "", Revision = "", Visibility = "";
    internal JsonObject? Data;
    internal bool Editable;
    internal bool Writable;
    internal Func<byte[]>? Load;
    internal long Size;
    internal ulong Stamp = (ulong)DateTime.UtcNow.ToFileTimeUtc();
    internal ulong Index;
    internal Entry(string path, Domain kind, bool dir = true)
    {
        Path = path;
        Kind = kind;
        Dir = dir;
        Index = Stable(path);
    }

    internal static ulong Stable(string path) => BitConverter.ToUInt64(
        SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())), 0) | 1;
    internal FI Info()
    {
        var attr = (Dir ? FileAttributes.Directory : FileAttributes.Archive)
            | FileAttributes.NotContentIndexed;
        if (!Dir && !Editable) attr |= FileAttributes.ReadOnly;
        return new FI {
            FileAttributes = (uint)attr, IndexNumber = Index,
            FileSize = (ulong)Size, AllocationSize = (ulong)((Size + 4095) & ~4095L),
            CreationTime = Stamp, LastAccessTime = Stamp, LastWriteTime = Stamp, ChangeTime = Stamp
        };
    }
}

internal sealed class Tree
{
    internal static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;
    internal readonly Dictionary<string,Entry> Nodes = new(Ci);
    internal readonly Dictionary<string,List<Entry>> Lists = new(Ci);
    internal readonly Entry Root;
    // One prefix per (domain, base). Descendants and in-progress writes share
    // canonical entries. Never resolve a chain of aliases or copy the vault.
    internal readonly Dictionary<string,Entry> Routes = new(Ci);
    internal readonly Dictionary<string,Entry> Files=new(Ci);
    internal readonly Dictionary<string,string[]> Libraries=new(Ci);
    internal readonly Dictionary<string,Entry> Members=new(Ci);
    internal string Resolve(string path)
    {
        if(Files.TryGetValue(path,out var file))return file.Path;
        if(!path.StartsWith(Bridge.DomainPath+@"\",StringComparison.OrdinalIgnoreCase))return path;
        int split=path.IndexOf('\\',Bridge.DomainPath.Length+1);
        if(split<0)return path;
        int end=path.IndexOf('\\',split+1);
        if(end<0)end=path.Length;
        return Routes.TryGetValue(path[..end],out var dest)?dest.Path+path[end..]:path;
    }
    internal string Account = "";
    internal int Docs, Busy, Failures, Kbs, Classes, Entities;
    internal bool Limited;
    internal Tree()
    {
        Root = new Entry(@"\", Domain.Root);
        Nodes.Add(Root.Path, Root);
        Lists.Add(Root.Path, []);
    }

    internal static string Clean(string name)
    {
        var s = Regex.Replace(name, """[\x00-\x1f<>:"/\\|?*\u202a-\u202e\u2066-\u2069]""", "_").Trim().TrimEnd('.', ' ');
        if (s.Length == 0) s = "_";
        if (Regex.IsMatch(s, @"^(con|nul|prn|aux|com[0-9¹²³]|lpt[0-9¹²³]|desktop\.ini|thumbs\.db)(\.|$)", RegexOptions.IgnoreCase)) s = "_" + s;
        if (s.Length > 112)
        {
            var ext = Path.GetExtension(s);
            if (ext.Length > 12) ext = "";
            var cut = 110 - ext.Length;
            if (char.IsHighSurrogate(s[cut-1])) cut--;
            s = s[..cut].TrimEnd('.', ' ') + ext;
        }
        return s;
    }

    internal static string Parent(string path) => Path.GetDirectoryName(path) ?? @"\";
    internal Entry Add(Entry parent, string label, Domain kind, string id = "", bool dir = true)
    {
        var safe = Clean(label);
        var path = Path.Combine(parent.Path, safe);
        if (Nodes.ContainsKey(path))
        {
            string ext = dir ? "" : Path.GetExtension(safe);
            string stem = safe[..(safe.Length - ext.Length)];
            string suffix = id.Length >= 8 ? id[^8..] : "2";
            path = Path.Combine(parent.Path, $"{stem} [{suffix}]{ext}");
            for (int i=3; Nodes.ContainsKey(path); i++) path = Path.Combine(parent.Path, $"{stem} [{suffix}-{i}]{ext}");
        }
        var e = new Entry(path, kind, dir) { Id = id, Kb = parent.Kb, Workspace = parent.Workspace,
            Type = parent.Type, Source = parent.Source, Visibility = parent.Visibility, Writable = parent.Writable };
        Nodes.Add(path,e);
        Lists[parent.Path].Add(e);
        if (dir) Lists.Add(path, []);
        return e;
    }
    internal Entry Text(Entry parent, string name, string value, Domain kind = Domain.Report)
    {
        var bytes = Encoding.UTF8.GetBytes(value.ReplaceLineEndings("\r\n"));
        var entry = Add(parent, name, kind, parent.Id, false);
        entry.Load = () => bytes;
        entry.Size = bytes.Length;
        return entry;
    }
}
