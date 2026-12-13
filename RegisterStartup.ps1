param([Parameter(Mandatory = $true)][string]$Application)

$ErrorActionPreference = 'Stop'
$target = (Resolve-Path -LiteralPath $Application).Path
$startupFolder = [Environment]::GetFolderPath([Environment+SpecialFolder]::Startup)
if ([string]::IsNullOrWhiteSpace($startupFolder)) { throw 'Windows Startup folder was not found.' }
$link = Join-Path $startupFolder 'ServiceStartupCheck.lnk'
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($link)
if ($shortcut.TargetPath -ne $target -or $shortcut.Arguments -ne '--open') {
    $shortcut.TargetPath = $target
    $shortcut.Arguments = '--open'
    $shortcut.WorkingDirectory = Split-Path -Parent $target
    $shortcut.Description = 'Open the local service startup panel'
    $shortcut.Save()
}
