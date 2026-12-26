using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text.RegularExpressions;

namespace Utopia.Folio;

internal static class ShellLink
{
    // Only fixed routes constructed from Utopia IDs can enter a shortcut or IPC request.
    private const string Id=@"[0-9a-f]{8}-(?:[0-9a-f]{4}-){3}[0-9a-f]{12}";
    private static readonly Regex Allowed=new(
        $@"\A(?:/|/kb/{Id}/(?:library(?:\?src={Id})?|graph(?:\?entity={Id}&focus={Id})?|review|ontology|doc/{Id})|members:{Id}:{Id}|(?:fact|property):{Id}(?::{Id})?)\z",
        RegexOptions.CultureInvariant);
    internal static bool Valid(string s)=>s.Length<256 && Allowed.IsMatch(s);

    [ComImport,Guid("000214F9-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILink
    {
        void GetPath(IntPtr p,int n,IntPtr data,uint flags);
        void GetIDList(out IntPtr p);
        void SetIDList(IntPtr p);
        void GetDescription(IntPtr p,int n);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)]string s);
        void GetWorkingDirectory(IntPtr p,int n);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)]string s);
        void GetArguments(IntPtr p,int n);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)]string s);
        void GetHotkey(out short key);
        void SetHotkey(short key);
        void GetShowCmd(out int show);
        void SetShowCmd(int show);
        void GetIconLocation(IntPtr p,int n,out int icon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)]string s,int i);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)]string s,uint flags);
        void Resolve(IntPtr hwnd,uint flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)]string s);
    }
    [ComImport,Guid("00000109-0000-0000-C000-000000000046"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPersist
    {
        void GetClassID(out Guid id);
        [PreserveSig] int IsDirty();
        void Load(IStream s);
        void Save(IStream s,[MarshalAs(UnmanagedType.Bool)]bool clear);
        void GetSizeMax(out long size);
    }
    [DllImport("ole32.dll",PreserveSig=false)]
    private static extern void CreateStreamOnHGlobal(IntPtr global,bool release,out IStream stream);

    internal static byte[] Make(string route,string description="Open in Utopia",int icon=-1)
    {
        if(!Valid(route))throw new InvalidDataException("Unexpected Utopia route.");
        var link=(ILink)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046"))!)!;
        try
        {
            var exe=Environment.ProcessPath!;
            link.SetPath(exe);
            link.SetWorkingDirectory(AppContext.BaseDirectory);
            link.SetArguments("--open \""+route+"\"");
            link.SetDescription(description);
            if(icon<0)link.SetIconLocation(exe,0);
            else link.SetIconLocation(Path.Combine(Environment.SystemDirectory,"shell32.dll"),icon);
            CreateStreamOnHGlobal(IntPtr.Zero,true,out var stream);
            try
            {
                ((IPersist)link).Save(stream,true);
                stream.Stat(out var stat,1);
                var content=new byte[checked((int)stat.cbSize)];
                stream.Seek(0,0,IntPtr.Zero);
                stream.Read(content,content.Length,IntPtr.Zero);
                return content;
            }
            finally{Marshal.ReleaseComObject(stream);}
        }
        finally{Marshal.ReleaseComObject(link);}
    }
}
