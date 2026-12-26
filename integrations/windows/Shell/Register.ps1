param([Parameter(Mandatory)][string]$InstallDir)
$ErrorActionPreference='Stop'
$id='{B9CE78AE-609B-4A77-85DD-63254595BC33}'
$dll=(Resolve-Path -LiteralPath (Join-Path $InstallDir 'FolioShell2.dll')).Path
$key="HKCU:\Software\Classes\CLSID\$id"
if(Test-Path "$key\InprocServer32"){
 if((Get-Item "$key\InprocServer32").GetValue('') -ne $dll){throw 'Class identifier already registered.'}
}
foreach($branch in @('','\InprocServer32','\ShellFolder','\DefaultIcon')){
 if(!(Test-Path "$key$branch")){New-Item "$key$branch" -Force|Out-Null}
}
Set-Item $key -Value 'Utopia objects'
Set-Item "$key\InprocServer32" -Value $dll
New-ItemProperty "$key\InprocServer32" -Name ThreadingModel -PropertyType String -Value Apartment -Force|Out-Null
New-ItemProperty "$key\ShellFolder" -Name Attributes -PropertyType DWord -Value 0x20000000 -Force|Out-Null
Set-Item "$key\DefaultIcon" -Value "$InstallDir\Utopia.Folio.exe,0"
