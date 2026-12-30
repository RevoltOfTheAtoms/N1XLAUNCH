# Builds N1XLaunch, installs it for this user, adds it to the Start menu and opens it at sign-in.
# Run it again to update. -Uninstall, or Uninstall N1XLaunch in the Start menu, removes it and the Copilot key helper;
# your launcher settings are kept.
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$target = "$env:LOCALAPPDATA\Programs\N1XLaunch"
$exe = "$target\N1XLaunch.exe"
$link = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\N1XLaunch.lnk"
$unlink = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\Uninstall N1XLaunch.lnk"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$new = -not (Test-Path $exe)

function Close-Launcher {
    Get-Process N1XLaunch -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | ForEach-Object { Stop-Process $_ -Force; $null = $_.WaitForExit(5000) }
}
function Move-Folder($from, $to) {
    for ($i = 0; ; $i++) {
        try { Rename-Item $from $to; return }
        catch { if ($i -eq 10) { throw }; Start-Sleep -Milliseconds 500 }  # a virus scanner can hold new files for a moment
    }
}
if ($Uninstall) {
    Close-Launcher
    try { & "$PSScriptRoot\copilot-key.ps1" -Remove }
    catch { Write-Warning "The Copilot key helper was not fully removed: $_" }  # such as when the approval is refused
    # A version from the installer has its own uninstaller, which also takes it off Windows' list of apps.
    if (Test-Path "$target\unins000.exe") { Start-Process "$target\unins000.exe" '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART' -Wait }
    # Each user has a task of their own. Earlier versions called it just N1XLaunch.
    Get-ScheduledTask N1XLaunch, "N1XLaunch-$([Security.Principal.WindowsIdentity]::GetCurrent().User.Value)" -ErrorAction SilentlyContinue |
        Unregister-ScheduledTask -Confirm:$false
    Remove-ItemProperty $run N1XLaunch -ErrorAction SilentlyContinue
    Remove-Item $link, $unlink, $target -Recurse -ErrorAction SilentlyContinue
    if (Test-Path $target) { throw "Some files are still in use. Close the programs that use $target and try again." }
    'N1XLaunch was removed.'
    return
}
# The PC's own processor; $env:PROCESSOR_ARCHITECTURE differs in an emulated PowerShell.
$machine = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').PROCESSOR_ARCHITECTURE
$arch = if ($machine -eq 'ARM64') { 'arm64' } else { 'x64' }
# Built next to the old version and then swapped. A version from the installer has .NET in its folder, and does not
# start when the files of both are mixed.
$next = "$target.new"; $old = "$target.old"
Remove-Item $next, $old -Recurse -ErrorAction SilentlyContinue
if ((Test-Path $next) -or (Test-Path $old)) { throw "Some files are still in use. Close the programs that use $next or $old and try again." }
dotnet publish "$PSScriptRoot\src\N1XLaunch.csproj" -c Release -r "win-$arch" --self-contained false -o $next -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
$null = New-Item "$next\uninstall" -ItemType Directory
Copy-Item "$PSScriptRoot\install.ps1", "$PSScriptRoot\copilot-key.ps1" "$next\uninstall"
Close-Launcher
if (Test-Path $target) {
    Copy-Item "$target\unins0*" $next  # so that Windows can still uninstall a version from the installer
    Move-Folder $target $old
}
Move-Folder $next $target
Remove-Item $old -Recurse -ErrorAction SilentlyContinue
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = $exe; $s.WorkingDirectory = $target; $s.Save()
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($unlink)
$s.TargetPath = "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe"; $s.IconLocation = $exe; $s.WorkingDirectory = $env:LOCALAPPDATA
$s.Arguments = "-NoProfile -ExecutionPolicy Bypass -Command `"`$null = Read-Host 'Press Enter to remove N1XLaunch, or close this window to keep it'; " +
    "try { & (Join-Path `$env:LOCALAPPDATA 'Programs\N1XLaunch\uninstall\install.ps1') -Uninstall } catch { `$_ }; `$null = Read-Host 'Press Enter to close'`""
$s.Save()
# On an update, keep the choice made with the switch in the launcher.
# Versions before the scheduled task used the Run key, which made the launcher wait for other programs.
if ($new -or (Get-ItemProperty $run).N1XLaunch) {
    $p = Start-Process $exe '--signin', 'on' -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw 'Opening at sign-in could not be set up.' }
}
"Installed: $exe"
