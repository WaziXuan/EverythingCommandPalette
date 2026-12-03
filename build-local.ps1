# Build, sign and install the x64 MSIX locally without the full Windows SDK.
# Needs: .NET 10 SDK, and a code-signing cert "CN=WaziXuan" in CurrentUser\My
# whose public part is trusted in LocalMachine\TrustedPeople.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$proj = Join-Path $root 'EverythingCmdPal\EverythingCmdPal.csproj'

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
