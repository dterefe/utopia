# Windows Shell integration

The Utopia tray command **Utopia objects** opens the per-user Shell namespace
`shell:::{B9CE78AE-609B-4A77-85DD-63254595BC33}`. Its children are virtual
Shell items. Knowledge bases and classes are browsable containers. Every
item clears SFGAO_FILESYSTEM. Explorer can reach a class through each
declared parent. A knowledge base starts with root classes, entities with
no resolved class and properties with no resolved domain.

Each class shows direct subclasses, direct members and applicable properties.
Attributes show the declared domain and literal datatype. Relations show
domain, range and which direction applies here. Ancestors participate in
both checks. An empty domain or range permits any class.

Use Open library on a knowledge base for its Windows Library. Use Open in
Utopia on a class or definition to edit its schema. On an entity, choose
Properties for values, qualifiers and directed relationships. Enter follows
a related entity. Back returns to the previous entity. Edit in Utopia
opens the current entity in the signed-in graph. Refresh reloads its values.
The existing Folio Library and WinFsp drive are separate entry points.

The x64 COM extension implements IShellFolder2, IPersistFolder2, IEnumIDList
and IContextMenu. The canonical key is knowledge-base UUID, kind and UUID.
The PIDL carries display metadata for fast enumeration and sorting. F2 sends
the previous label and the requested name to the current-user tray. The tray
checks identity, role, current state and Utopia permissions before writing.
Refresh after external changes. An interrupted write may have reached the server.
Check the new label before retrying.

## Build and install

Use x64 LLVM-MinGW with the following commands from this directory.

    clang++ -std=c++20 -O2 -static -shared Namespace.cpp -o FolioShell2.dll -lshell32 -lshlwapi -lole32 -loleaut32 -luuid -lpropsys -ladvapi32
    clang++ -std=c++20 -static Test.cpp -o Test.exe -lshell32 -lshlwapi -lole32 -loleaut32 -luuid -lpropsys -ladvapi32
    .\Test.exe

Build the Windows tray from the parent directory and copy the DLL alongside
Utopia.Folio.exe. Build the matching web client in web using the frozen pnpm
lockfile and Vite. Copy its dist contents into Web beside the tray. The embedded
window loads this bundle for ontology selections. The Utopia server handles
all API calls. Register the DLL for this Windows user using Register.ps1
-InstallDir followed by the installed directory. Run Utopia.Folio.exe --register
to associate .utclass, .utprop and .utentity. No admin privileges are required.

The test uses mock responses only. It never writes to the vault or the live API.
