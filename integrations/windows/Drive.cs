using Fsp;
using Fsp.Interop;
using FI = Fsp.Interop.FileInfo;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Utopia.Folio;

internal sealed class Drive(Bridge backend) : FileSystemBase
{
    internal sealed class Handle(Entry entry)
    {
        internal readonly Entry Item = entry;
        internal byte[]? Bytes;
        internal bool Writing;
        internal bool Closed;
    }

    private readonly byte[] security = OwnerSecurity();
    private static byte[] OwnerSecurity()
    {
        var owner = WindowsIdentity.GetCurrent().User!.Value;
        var descriptor = new RawSecurityDescriptor($"O:{owner}G:{owner}D:P(A;;FA;;;{owner})");
        var data = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(data,0);
        return data;
    }

    public override int Init(object host)
    {
        var h = (FileSystemHost)host;
        h.SectorSize = 512;
        h.SectorsPerAllocationUnit = 8;
        h.MaxComponentLength = 255;
        h.VolumeCreationTime = (ulong)DateTime.UtcNow.ToFileTimeUtc();
        h.VolumeSerialNumber = backend.Serial;
        h.FileInfoTimeout = 400;
        h.DirInfoTimeout = 400;
        h.CaseSensitiveSearch = false;
        h.CasePreservedNames = true;
        h.UnicodeOnDisk = true;
        h.PersistentAcls = true;
        h.PostCleanupWhenModifiedOnly = false;
        h.FlushAndPurgeOnCleanup = true;
        h.FileSystemName = "Utopia";
        return STATUS_SUCCESS;
    }
    public override int GetVolumeInfo(out VolumeInfo info)
    {
        info = default;
        var disk = new DriveInfo(Path.GetPathRoot(backend.Local)!);
        info.TotalSize = (ulong)disk.TotalSize;
        info.FreeSize = (ulong)disk.AvailableFreeSpace;
        info.SetVolumeLabel("Utopia");
        return STATUS_SUCCESS;
    }
    public override int ExceptionHandler(Exception ex)
    {
        backend.Error(ex);
        return ex switch
        {
            UnauthorizedAccessException => STATUS_ACCESS_DENIED,
            FileNotFoundException => STATUS_OBJECT_NAME_NOT_FOUND,
            ArgumentException => STATUS_OBJECT_NAME_INVALID,
            InvalidDataException => STATUS_INVALID_PARAMETER,
            _ => STATUS_IO_DEVICE_ERROR
        };
    }

    public override int GetSecurityByName(string path, out uint attributes, ref byte[] descriptor)
    {
        attributes = 0;
        var node = backend.Find(path);
        if (node == null) return Missing(path);
        attributes = node.Info().FileAttributes;
        if (descriptor != null) descriptor = security;
        return STATUS_SUCCESS;
    }
    private int Missing(string path) => backend.Find(Tree.Parent(path)) == null ?
        STATUS_OBJECT_PATH_NOT_FOUND : STATUS_OBJECT_NAME_NOT_FOUND;
    public override int GetSecurity(object obj, object desc, ref byte[] descriptor)
    {
        descriptor = security;
        return STATUS_SUCCESS;
    }
    public override int Open(string path, uint options, uint access, out object node, out object desc, out FI info, out string name)
    {
        node = desc = null!; name = null!; info = default;
        var e = backend.Find(path);
        if (e == null) return Missing(path);
        if (!e.Dir && !e.Editable && (access & 6) != 0) return STATUS_ACCESS_DENIED;
        info = e.Info();
        node = e;
        desc = new Handle(e);
        name = path.StartsWith(@"\Records\",StringComparison.OrdinalIgnoreCase) || path.StartsWith(Bridge.DomainPath+@"\",StringComparison.OrdinalIgnoreCase) ? path : e.Path;
        return STATUS_SUCCESS;
    }
    public override int Create(string path, uint options, uint access, uint attributes, byte[] sd, ulong alloc,
        out object node, out object desc, out FI info, out string name)
    {
        node = desc = null!; name = null!; info = default;
        if (backend.Find(path) != null) return STATUS_OBJECT_NAME_COLLISION;
        var parent = backend.Find(Tree.Parent(path));
        if (parent == null || !parent.Dir) return STATUS_OBJECT_PATH_NOT_FOUND;
        var label = Path.GetFileName(path);
        if (label != Tree.Clean(label) || label.StartsWith("~$") || label.EndsWith(".tmp",StringComparison.OrdinalIgnoreCase))
            return STATUS_OBJECT_NAME_INVALID;
        var isDir = (options & FILE_DIRECTORY_FILE) != 0;
        if (alloc > Bridge.MaxFile && !isDir) return STATUS_DISK_FULL;
        var e = backend.Create(parent, label, isDir);
        if (e == null) return STATUS_ACCESS_DENIED;
        var handle = new Handle(e);
        if (!isDir) backend.Resize(handle,0);
        node = e;
        desc = handle;
        name = path.StartsWith(@"\Records\",StringComparison.OrdinalIgnoreCase) || path.StartsWith(Bridge.DomainPath+@"\",StringComparison.OrdinalIgnoreCase) ? path : e.Path;
        info = e.Info();
        return STATUS_SUCCESS;
    }
    public override int GetFileInfo(object obj, object desc, out FI info)
    {
        info = ((Entry)obj).Info();
        return STATUS_SUCCESS;
    }
    public override int GetDirInfoByName(object obj, object desc, string child, out string name, out FI info)
    {
        name = null!; info = default;
        var e = backend.Find(Path.Combine(((Entry)obj).Path,child));
        if (e == null) return STATUS_OBJECT_NAME_NOT_FOUND;
        name = ((Entry)obj).Kind==Domain.View ? child : e.Name; info = e.Info();
        return STATUS_SUCCESS;
    }
    public override bool ReadDirectoryEntry(object obj, object desc, string pattern, string marker, ref object context,
        out string name, out FI info)
    {
        if (context == null)
        {
            var parent = (Entry)obj;
            var rows = new List<(string, FI)>();
            if (parent.Path != @"\")
            {
                rows.Add((".",parent.Info()));
                rows.Add(("..",(backend.Find(Tree.Parent(parent.Path)) ?? parent).Info()));
            }
            rows.AddRange(backend.List(parent).OrderBy(n=>n.Name,Tree.Ci).Select(n=>(n.Name,n.Info())));
            int start = string.IsNullOrEmpty(marker) ? 0 : rows.FindIndex(r=>Tree.Ci.Equals(r.Item1,marker)) + 1;
            if (start==0 && !string.IsNullOrEmpty(marker))
                rows.RemoveAll(r=>r.Item1 is "." or ".." || Tree.Ci.Compare(r.Item1,marker)<=0);
            context = rows.Skip(start).GetEnumerator();
        }
        var iter = (IEnumerator<(string,FI)>)context;
        if (iter.MoveNext()) { (name,info) = iter.Current; return true; }
        name = null!; info = default; return false;
    }
    public override int Read(object obj, object desc, IntPtr buffer, ulong offset, uint length, out uint transferred)
    {
        transferred = 0;
        var h = (Handle)desc;
        if (h.Item.Dir) return STATUS_FILE_IS_A_DIRECTORY;
        if (length==0) return STATUS_SUCCESS;
        if (offset >= (ulong)h.Item.Size) return STATUS_END_OF_FILE;
        transferred = backend.Read(h,buffer,offset,length);
        return transferred == 0 ? STATUS_END_OF_FILE : STATUS_SUCCESS;
    }
    public override int Write(object obj, object desc, IntPtr buffer, ulong offset, uint length, bool append,
        bool constrained, out uint transferred, out FI info)
    {
        var h = (Handle)desc; var e = h.Item;
        transferred = 0; info = e.Info();
        if (!e.Editable || e.Dir) return STATUS_ACCESS_DENIED;
        if (append) offset = (ulong)e.Size;
        if (constrained) length = offset >= (ulong)e.Size ? 0 : (uint)Math.Min((ulong)e.Size - offset, length);
        if (offset > Bridge.MaxFile || length > Bridge.MaxFile - offset) return STATUS_DISK_FULL;
        if (length > 0) backend.Write(h,buffer,(long)offset,(int)length);
        transferred = length; info = e.Info();
        return STATUS_SUCCESS;
    }
    public override int Overwrite(object obj, object desc, uint attrs, bool replace, ulong alloc, out FI info)
    {
        info = default;
        if (!((Entry)obj).Editable) return STATUS_ACCESS_DENIED;
        if (alloc > Bridge.MaxFile) return STATUS_DISK_FULL;
        backend.Resize((Handle)desc,0);
        info = ((Entry)obj).Info();
        return STATUS_SUCCESS;
    }
    public override int SetFileSize(object obj, object desc, ulong size, bool allocationOnly, out FI info)
    {
        var e = (Entry)obj; info = e.Info();
        if (!e.Editable || e.Dir) return STATUS_ACCESS_DENIED;
        if (size > Bridge.MaxFile) return STATUS_DISK_FULL;
        if (!allocationOnly || size < (ulong)e.Size) backend.Resize((Handle)desc,(long)size);
        info = e.Info();
        return STATUS_SUCCESS;
    }
    public override int SetBasicInfo(object obj, object desc, uint attrs, ulong created, ulong accessed,
        ulong written, ulong changed, out FI info)
    {
        var e = (Entry)obj;
        if (e.Editable && written != 0 && written < long.MaxValue) e.Stamp = written;
        info = e.Info(); return STATUS_SUCCESS;
    }
    public override int Flush(object obj, object desc, out FI info)
    {
        info = default;
        if (obj is Entry e)
        {
            if (desc is Handle h && h.Writing) backend.Flush(h);
            info = e.Info();
        }
        return STATUS_SUCCESS;
    }
    public override void Cleanup(object obj, object desc, string path, uint flags)
    {
        if (desc is Handle h) backend.End(h,(flags & CleanupDelete) != 0);
    }
    public override void Close(object obj, object desc)
    {
        if (desc is Handle h) backend.End(h,false);
    }
    public override int CanDelete(object obj, object desc, string path) =>
        backend.Discardable((Entry)obj) ? STATUS_SUCCESS : STATUS_ACCESS_DENIED;
    public override int Rename(object obj, object desc, string path, string target, bool replace)
    {
        if (Tree.Ci.Equals(path,target) && path==target) return STATUS_SUCCESS;
        if (backend.Find(target) != null && !Tree.Ci.Equals(path,target)) return STATUS_OBJECT_NAME_COLLISION;
        if (Tree.Clean(Path.GetFileName(target))!=Path.GetFileName(target)) return STATUS_OBJECT_NAME_INVALID;
        return backend.Rename((Entry)obj, target) ? STATUS_SUCCESS : STATUS_ACCESS_DENIED;
    }
}
