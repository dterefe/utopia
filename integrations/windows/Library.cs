using System.Runtime.InteropServices;

namespace Utopia.Folio;

// Work through IShellLibrary so Windows preserves unrelated library locations,
// display settings and default save folders.
internal static class Library
{
    internal static string FilePath=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        @"Microsoft\Windows\Libraries\Folio.library-ms");
    [ComImport,Guid("11A66EFA-382E-451A-9234-1E0E12EF3085"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ILibrary
    {
        void LoadLibraryFromItem(IntPtr item,uint mode);
        void LoadLibraryFromKnownFolder(ref Guid id,uint mode);
        void AddFolder(IntPtr f);
        void RemoveFolder(IntPtr f);
        void GetFolders(uint filter,ref Guid iid,[MarshalAs(UnmanagedType.Interface)] out IItems folders);
        void ResolveFolder(IntPtr f,uint timeout,ref Guid iid,out IntPtr o);
        void GetDefaultSaveFolder(uint kind,ref Guid iid,out IntPtr o);
        void SetDefaultSaveFolder(uint kind,IntPtr f);
        void GetOptions(out uint opts);
        void SetOptions(uint mask,uint opts);
        void GetFolderType(out Guid g);
        void SetFolderType(ref Guid g);
        void GetIcon(out IntPtr s);
        void SetIcon([MarshalAs(UnmanagedType.LPWStr)] string s);
        void Commit();
        void Save(IntPtr f,[MarshalAs(UnmanagedType.LPWStr)] string name,uint flags,out IntPtr o);
        void SaveInKnownFolder(ref Guid folder,[MarshalAs(UnmanagedType.LPWStr)] string name,uint flags,out IntPtr o);
    }
    [ComImport,Guid("B63EA76D-1F85-456F-A19C-48159EFA858B"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IItems
    {
        void BindToHandler(IntPtr bc,ref Guid bhid,ref Guid iid,out IntPtr o);
        void GetPropertyStore(int flags,ref Guid iid,out IntPtr o);
        void GetPropertyDescriptionList(IntPtr key,ref Guid iid,out IntPtr o);
        void GetAttributes(int flags,uint mask,out uint result);
        void GetCount(out uint count);
        void GetItemAt(uint index,out IntPtr item);
    }
    [DllImport("shell32.dll",CharSet=CharSet.Unicode,PreserveSig=false)]
    private static extern void SHCreateItemFromParsingName(string path,IntPtr bc,ref Guid iid,out IntPtr item);
    [DllImport("shell32.dll",PreserveSig=false)]
    private static extern void SHGetIDListFromObject(IntPtr item,out IntPtr list);
    [DllImport("shell32.dll",PreserveSig=false)]
    private static extern void SHGetNameFromIDList(IntPtr list,uint mode,[MarshalAs(UnmanagedType.LPWStr)]out string path);
    [DllImport("shell32.dll",CharSet=CharSet.Unicode)]
    private static extern void SHChangeNotify(uint type,uint flags,string path,IntPtr extra);

    private static ILibrary Create()=> (ILibrary)Activator.CreateInstance(
        Type.GetTypeFromCLSID(new Guid("D9B3211D-E57F-4426-AAEF-30A806ADD397"))!)!;
    private static IntPtr Item(string file)
    {
        Guid iid=new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        SHCreateItemFromParsingName(file,IntPtr.Zero,ref iid,out var item);
        return item;
    }
    private static string PathOf(IntPtr item)
    {
        SHGetIDListFromObject(item,out var list);
        try{SHGetNameFromIDList(list,0x80058000,out string path);return path;}
        finally{Marshal.FreeCoTaskMem(list);}
    }
    internal static void TestFile(string file)
    {
        if(File.Exists(file))return;
        if(!file.EndsWith("Folio-test.library-ms",StringComparison.OrdinalIgnoreCase))throw new ArgumentException();
        var lib=Create();
        var directory=Item(Path.GetDirectoryName(file)!);
        try{lib.Save(directory,"Folio-test",0,out var item);Marshal.Release(item);}
        finally{Marshal.Release(directory);Marshal.ReleaseComObject(lib);}
    }
    internal static bool Set(string file,string target,bool? include)
    {
        if(!File.Exists(file))throw new FileNotFoundException("Folio is missing.");
        var lib=Create();
        try
        {
            var input=Item(file);
            try{lib.LoadLibraryFromItem(input,include.HasValue?2u:0u);}
            finally{Marshal.Release(input);}
            var iid=typeof(IItems).GUID;
            lib.GetFolders(3,ref iid,out var items);
            bool found=false,changed=false;
            try
            {
                items.GetCount(out uint count);
                for(uint i=0;i<count;i++)
                {
                    items.GetItemAt(i,out var current);
                    try
                    {
                        if(!Tree.Ci.Equals(PathOf(current).TrimEnd('\\'),target.TrimEnd('\\'))) continue;
                        found=true;
                        if(include==false){lib.RemoveFolder(current);changed=true;}
                    }
                    finally{Marshal.Release(current);}
                }
            }
            finally{Marshal.ReleaseComObject(items);}
            if(include==true && !found)
            {
                var folder=Item(target);
                try{lib.AddFolder(folder);changed=true;}
                finally{Marshal.Release(folder);}
            }
            if(changed)
            {
                lib.Commit();
                SHChangeNotify(0x2000,0x5,file,IntPtr.Zero);
            }
            return changed?include!.Value:found;
        }
        finally{Marshal.ReleaseComObject(lib);}
    }
}
