# Build, sign and install the x64 MSIX locally without the full Windows SDK.
# Needs: .NET 10 SDK, and a code-signing cert "CN=WaziXuan" in CurrentUser\My
# whose public part is trusted in LocalMachine\TrustedPeople.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'EverythingCmdPal\EverythingCmdPal.csproj'

# Windows refuses to reinstall the same package version with new contents,
# so bump the revision (4th) part of the manifest version on every build.
$manifest = Join-Path $root 'EverythingCmdPal\Package.appxmanifest'
$text = Get-Content $manifest -Raw
$text = [regex]::Replace($text, '(<Identity[^>]*?Version=")(\d+)\.(\d+)\.(\d+)\.(\d+)(")', {
    param($m) "$($m.Groups[1].Value)$($m.Groups[2].Value).$($m.Groups[3].Value).$($m.Groups[4].Value).$([int]$m.Groups[5].Value + 1)$($m.Groups[6].Value)" })
Set-Content $manifest $text -NoNewline -Encoding utf8
Remove-Item (Join-Path $root 'EverythingCmdPal\AppPackages') -Recurse -Force -ErrorAction SilentlyContinue

dotnet build $proj -c Release -p:Platform=x64 -p:RuntimeIdentifier=win-x64 -p:AppxBundle=Never `
    "-p:CsWinRTWindowsMetadata=$env:SystemRoot\System32\WinMetadata"
if ($LASTEXITCODE) { throw "build failed" }

$msix = Get-ChildItem (Join-Path $root 'EverythingCmdPal\AppPackages') -Recurse -Filter '*_x64.msix' |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1 -ExpandProperty FullName
$cert = Get-ChildItem Cert:\CurrentUser\My | Where-Object Subject -eq 'CN=WaziXuan' | Select-Object -First 1
if (-not $cert) { throw "signing cert CN=WaziXuan not found" }
$signtool = Get-ChildItem "$env:USERPROFILE\.nuget\packages\microsoft.windows.sdk.buildtools" -Recurse -Filter signtool.exe |
    Where-Object FullName -match '\\x64\\' | Select-Object -First 1 -ExpandProperty FullName
& $signtool sign /fd SHA256 /sha1 $cert.Thumbprint /s My $msix
if ($LASTEXITCODE) { throw "signing failed" }

Add-AppxPackage -Path $msix -ForceApplicationShutdown -ForceUpdateFromAnyVersion
# Restart Command Palette so it reloads the extension.
Stop-Process -Name Microsoft.CmdPal.UI -Force -ErrorAction SilentlyContinue
Start-Process 'shell:AppsFolder\Microsoft.CommandPalette_8wekyb3d8bbwe!App'
"Installed $msix"
