<#
.SYNOPSIS
  Builds dist\NetTurnstile-<version>-Setup.exe.

.DESCRIPTION
  Publishes the app together with the .NET runtime, so the people who install it need nothing else,
  then packs it with Inno Setup (https://jrsoftware.org/isinfo.php). The version comes from NetTurnstile.csproj.

.EXAMPLE
  .\installer\build.ps1
#>
param(
    # Path to ISCC.exe when Inno Setup is not on PATH or in its usual folder.
    [string]$Iscc
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$version = ([xml](Get-Content "$root\NetTurnstile.csproj")).Project.PropertyGroup.Version
$dist = "$root\dist"
$app = "$dist\app"

if (-not $Iscc) {
    $Iscc = (Get-Command ISCC.exe -ErrorAction SilentlyContinue).Source
    if (-not $Iscc) {
        $Iscc = "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe", "$env:ProgramFiles\Inno Setup 7\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup 7\ISCC.exe" |
            Where-Object { Test-Path $_ } | Select-Object -First 1
    }
}
if (-not $Iscc -or -not (Test-Path $Iscc)) { throw 'Inno Setup was not found. Install it, or pass -Iscc <path to ISCC.exe>.' }

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
# Without debug information the files do not carry the path of the folder they were built in.
dotnet publish "$root\NetTurnstile.csproj" -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $app --nologo -v quiet
if ($LASTEXITCODE) { throw 'dotnet publish failed.' }
# Debug symbols and API documentation are of no use to someone running the app.
Get-ChildItem $app -Recurse -Include *.pdb, *.xml | Remove-Item

& $Iscc /Qp "/DAppVersion=$version" "/DSource=$app" "$PSScriptRoot\NetTurnstile.iss"
if ($LASTEXITCODE) { throw 'Inno Setup failed.' }

$setup = Get-Item "$dist\NetTurnstile-$version-Setup.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$setup.sha256" "$hash  $($setup.Name)" -Encoding ascii
'{0}  ({1:N1} MB)' -f $setup.FullName, ($setup.Length / 1MB)
"SHA-256  $hash"
