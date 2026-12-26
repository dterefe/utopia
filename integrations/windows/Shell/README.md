# Windows Shell integration

The Utopia tray command **Utopia objects** opens the per-user Shell namespace
`shell:::{B9CE78AE-609B-4A77-85DD-63254595BC32}`. Its children are virtual
Shell items. Neither SFGAO_FILESYSTEM nor SFGAO_FOLDER is set on them.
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

    clang++ -std=c++20 -O2 -static -shared Namespace.cpp -o FolioShell.dll -lshell32 -lshlwapi -lole32 -loleaut32 -luuid -lpropsys -ladvapi32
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
