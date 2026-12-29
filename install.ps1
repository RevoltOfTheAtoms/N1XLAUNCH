# Builds N1XLaunch for this PC's processor (x64 or ARM64), installs it for this user, adds it to the Start menu and opens it at sign-in.
# Run it again to update. -Uninstall removes it; your launcher settings are kept.
param([switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$target = "$env:LOCALAPPDATA\Programs\N1XLaunch"
$exe = "$target\N1XLaunch.exe"
$link = "$env:APPDATA\Microsoft\Windows\Start Menu\Programs\N1XLaunch.lnk"
$run = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$new = -not (Test-Path $exe)

Get-Process N1XLaunch -ErrorAction SilentlyContinue | Where-Object Path -eq $exe | Stop-Process
if ($Uninstall) {
    Unregister-ScheduledTask N1XLaunch -Confirm:$false -ErrorAction SilentlyContinue
    Remove-ItemProperty $run N1XLaunch -ErrorAction SilentlyContinue
    Remove-Item $link, $target -Recurse -ErrorAction SilentlyContinue
    'N1XLaunch was removed.'
    return
}
Start-Sleep -Milliseconds 500
dotnet publish "$PSScriptRoot\src\N1XLaunch.csproj" -c Release -o $target -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
$s = (New-Object -ComObject WScript.Shell).CreateShortcut($link)
$s.TargetPath = $exe; $s.WorkingDirectory = $target; $s.Save()
# On an update, keep the choice made with the switch in the launcher.
# Versions before the scheduled task used the Run key, which made the launcher wait for other programs.
if ($new -or (Get-ItemProperty $run).N1XLaunch) {
    $p = Start-Process $exe '--signin', 'on' -Wait -PassThru
    if ($p.ExitCode -ne 0) { throw 'Opening at sign-in could not be set up.' }
}
"Installed: $exe"
