# Lets you choose N1XLaunch Dev for the Copilot key in Windows Settings.
# Windows only lists signed, packaged apps there, so this packages a small helper and signs it with a new
# certificate. Trusting that certificate needs administrator approval. -Remove undoes everything.
# -BuildOnly makes the signed package without installing it. -Release 1.0.1 does that for the installer: the package
# includes .NET and gets that version, and the installer's administrator commands are saved next to it.
param([switch]$Remove, [switch]$BuildOnly, [string]$Release)
$ErrorActionPreference = 'Stop'
$subject = 'CN=N1XLaunchDev'
$work = "$env:LOCALAPPDATA\N1XLaunchDev\copilot-key"

# The administrator command that replaces the trusted certificate, encoded for PowerShell. Without a new certificate it
# only removes the old one. Everything the step needs is in its command line: files and modules in the user's folders
# could be swapped by another program while Windows asks for approval. That is why it uses .NET and full paths instead
# of cmdlets such as Import-Certificate.
function Get-TrustCommand([byte[]]$new) {
    $command = "`$s = [Security.Cryptography.X509Certificates.X509Store]::new('TrustedPeople', 'LocalMachine'); `$s.Open('ReadWrite'); " +
        "foreach (`$c in @(`$s.Certificates)) { if (`$c.Subject -eq '$subject') { `$s.Remove(`$c) } }"
    if ($new) { $command += "; `$s.Add([Security.Cryptography.X509Certificates.X509Certificate2]::new([Convert]::FromBase64String('$([Convert]::ToBase64String($new))')))" }
    # The exit code is the Windows error code, so no log file is needed.
    $command = "`$ErrorActionPreference = 'Stop'; try { $command } catch { `$e = `$_.Exception.GetBaseException().HResult; if (`$e -eq 0) { `$e = 1 }; exit `$e }"
    [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($command))
}
function Set-TrustedCertificate([byte[]]$new) {
    $p = Start-Process "$([Environment]::SystemDirectory)\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -WindowStyle Hidden -Wait -PassThru `
        -ArgumentList "-NoProfile -NonInteractive -EncodedCommand $(Get-TrustCommand $new)"
    if ($p.ExitCode -ne 0) { throw "The administrator step failed: $([ComponentModel.Win32Exception]::new($p.ExitCode).Message) ($($p.ExitCode))" }
}

if ($Remove) {
    Get-AppxPackage N1XLaunchDev | Remove-AppxPackage
    if (Get-ChildItem Cert:\LocalMachine\TrustedPeople | Where-Object Subject -eq $subject) { Set-TrustedCertificate }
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
$dotnet = if ($Release) { '--self-contained', 'true', '-p:PublishSingleFile=true', '-p:PublishTrimmed=true' } else { '--self-contained', 'false' }
dotnet publish "$PSScriptRoot\key\N1XLaunchKey.csproj" -c Release -r "win-$arch" @dotnet -o "$work\files" -v q --nologo
if ($LASTEXITCODE -ne 0) { throw 'The build failed.' }
$manifest = "$work\files\AppxManifest.xml"
$text = (Get-Content $manifest -Raw).Replace('ProcessorArchitecture="arm64"', "ProcessorArchitecture=`"$arch`"")
if ($Release) { $text = $text.Replace('Version="0.1.0.0"', "Version=`"$($Release -replace '-.*').0`"") }
Set-Content $manifest $text -Encoding utf8
$package = "$work\N1XLaunchKey.msix"
$log = & "$sdk\makeappx.exe" pack /o /d "$work\files" /p $package
if ($LASTEXITCODE -ne 0) { $log; throw 'Packaging failed.' }

$cert = New-SelfSignedCertificate -Type Custom -Subject $subject -FriendlyName 'N1XLaunch Dev Copilot key helper' `
    -CertStoreLocation Cert:\CurrentUser\My -KeyUsage DigitalSignature -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddYears(5) `
    -TextExtension '2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}'
try {
    $log = & "$sdk\signtool.exe" sign /fd SHA256 /sha1 $cert.Thumbprint $package
    if ($LASTEXITCODE -ne 0) { $log; throw 'Signing failed.' }
}
# Without the private key, nobody can sign anything else that this laptop would trust.
finally {
    Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey
    Get-ChildItem Cert:\CurrentUser\CA | Where-Object Subject -eq $subject | Remove-Item  # public copy Windows adds
}
if ($Release) {
    [IO.File]::WriteAllText("$work\trust.txt", (Get-TrustCommand $cert.RawData))
    [IO.File]::WriteAllText("$work\untrust.txt", (Get-TrustCommand))
}
if ($BuildOnly -or $Release) {
    $null = Export-Certificate -Cert $cert -FilePath "$work\N1XLaunch.cer"  # for installing the package by hand
    "Built: $package"
    return
}

Set-TrustedCertificate $cert.RawData
Get-AppxPackage N1XLaunchDev | Remove-AppxPackage
Add-AppxPackage $package
'Done. In Settings > Bluetooth & devices > Keyboard, set the Copilot key to "Open an app" and select N1XLaunch Dev.'
Start-Process 'ms-settings:personalization-textinput-copilot-hardwarekey'
