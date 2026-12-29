# Lets you choose N1XLaunch for the Copilot key in Windows Settings.
# Windows only lists signed, packaged apps there, so this packages a small helper and signs it with a new
# certificate. Trusting that certificate needs administrator approval. -Remove undoes everything.
# -BuildOnly makes the signed package without installing it.
param([switch]$Remove, [switch]$BuildOnly)
$ErrorActionPreference = 'Stop'
$subject = 'CN=N1XLaunch'
$work = "$env:LOCALAPPDATA\N1XLaunch\copilot-key"

# Uses no files: another program could swap them while the approval prompt is open.
function Invoke-Elevated([string]$command) {
    $code = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes("`$ErrorActionPreference='Stop'; try { $command } catch { exit `$_.Exception.HResult }"))
    $p = Start-Process powershell.exe -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ArgumentList "-NoProfile -EncodedCommand $code"
    if ($p.ExitCode -ne 0) { throw "The administrator step failed. $([ComponentModel.Win32Exception]::new($p.ExitCode).Message)" }
}
$forget = "Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Subject -eq '$subject' | Remove-Item"

if ($Remove) {
    Get-AppxPackage N1XLaunch | Remove-AppxPackage
    if (Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Subject -eq $subject) { Invoke-Elevated $forget }
    'The Copilot key helper and its certificate were removed.'
    return
}

# The PC's own processor; $env:PROCESSOR_ARCHITECTURE differs in an emulated PowerShell.
$machine = (Get-ItemProperty 'HKLM:\SYSTEM\CurrentControlSet\Control\Session Manager\Environment').PROCESSOR_ARCHITECTURE
$arch = if ($machine -eq 'ARM64') { 'arm64' } else { 'x64' }
$sdk = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\*\makeappx.exe" -ErrorAction SilentlyContinue |
    Where-Object { $_.Directory.Name -in $arch, 'x64', 'x86' -and (Test-Path "$($_.DirectoryName)\signtool.exe") } |
    Sort-Object { $_.Directory.Name -ne $arch } | Select-Object -First 1 -ExpandProperty DirectoryName
if (-not $sdk) { throw 'The Windows SDK signing tools were not found.' }

if (Test-Path $work) { Remove-Item $work -Recurse }
$null = New-Item $work -ItemType Directory
dotnet publish "$PSScriptRoot\key\N1XLaunchKey.csproj" -c Release -r "win-$arch" --self-contained false -o "$work\files" -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
$manifest = "$work\files\AppxManifest.xml"
(Get-Content $manifest -Raw).Replace('ProcessorArchitecture="x64"', "ProcessorArchitecture=`"$arch`"") | Set-Content $manifest -Encoding utf8
$package = "$work\N1XLaunchKey.msix"
$log = & "$sdk\makeappx.exe" pack /o /d "$work\files" /p $package
if ($LASTEXITCODE -ne 0) { $log; throw 'Packaging failed.' }

$cert = New-SelfSignedCertificate -Type Custom -Subject $subject -FriendlyName 'N1XLaunch Copilot key helper' `
    -CertStoreLocation Cert:\CurrentUser\My -KeyUsage DigitalSignature -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(5) `
    -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
try {
    $log = & "$sdk\signtool.exe" sign /fd SHA256 /sha1 $cert.Thumbprint $package
    if ($LASTEXITCODE -ne 0) { $log; throw 'Signing failed.' }
    $public = [Convert]::ToBase64String($cert.RawData)
}
# Without the private key, nobody can sign anything else that this PC would trust.
finally {
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey
    Get-ChildItem Cert:\CurrentUser\CA | Where-Object Subject -eq $subject | Remove-Item  # public copy Windows adds
}
if ($BuildOnly) { "Built: $package"; return }

Invoke-Elevated ("$forget; `$store = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPeople', 'LocalMachine'); `$store.Open('ReadWrite'); " +
    "`$store.Add([Security.Cryptography.X509Certificates.X509Certificate2]::new([Convert]::FromBase64String('$public')))")
Get-AppxPackage N1XLaunch | Remove-AppxPackage
Add-AppxPackage $package
'Done. In Settings > Bluetooth & devices > Keyboard, set the Copilot key to "Open an app" and select N1XLaunch.'
Start-Process 'ms-settings:personalization-textinput-copilot-hardwarekey'
