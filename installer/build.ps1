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
        # Wherever Inno Setup 6 or 7 puts itself; the newest one found.
        $Iscc = Get-Item "${env:ProgramFiles(x86)}\Inno Setup *\ISCC.exe", "$env:ProgramFiles\Inno Setup *\ISCC.exe", "$env:LOCALAPPDATA\Programs\Inno Setup *\ISCC.exe" -ErrorAction SilentlyContinue |
            Sort-Object { $_.Directory.Name } | Select-Object -Last 1 -ExpandProperty FullName
    }
}
if (-not $Iscc -or -not (Test-Path $Iscc)) { throw 'Inno Setup was not found. Install it, or pass -Iscc <path to ISCC.exe>.' }

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
# Without debug information the files do not carry the path of the folder they were built in.
dotnet publish "$root\NetTurnstile.csproj" -c Release -r win-x64 --self-contained true -p:DebugType=none -p:DebugSymbols=false -o $app --nologo -v quiet
if ($LASTEXITCODE) { throw 'dotnet publish failed.' }
# Debug symbols and API documentation are of no use to someone running the app.
Get-ChildItem $app -Recurse -Include *.pdb, *.xml | Remove-Item

# The country list is not kept in the repository. Every release ships the one that is current on the day it is built.
# It comes from https://github.com/sapics/ip-location-db (server-country, public domain).
$source = 'https://github.com/sapics/ip-location-db/releases/download'
$ProgressPreference = 'SilentlyContinue'
$packed = [IO.Compression.GZipStream]::new([IO.File]::Create("$app\countries.csv.gz"), [IO.Compression.CompressionLevel]::Optimal)
try {
    $bytes = [Text.Encoding]::ASCII.GetBytes("# $([DateTime]::UtcNow.ToString('yyyy-MM-dd'))`n")
    $packed.Write($bytes, 0, $bytes.Length)
    foreach ($list in 'server-country-ipv4.csv', 'server-country-ipv6.csv') {
        Invoke-WebRequest "$source/latest/$list" -OutFile "$dist\$list" -UseBasicParsing
        Invoke-WebRequest "$source/checksum/$list.sha256" -OutFile "$dist\$list.sha256" -UseBasicParsing
        $published = (Get-Content "$dist\$list.sha256" -Raw).Split(' ')[0]
        if ((Get-FileHash "$dist\$list" -Algorithm SHA256).Hash -ne $published) { throw "$list does not match its published checksum." }
        $bytes = [IO.File]::ReadAllBytes("$dist\$list")
        $packed.Write($bytes, 0, $bytes.Length)
        $packed.WriteByte(10)
        Remove-Item "$dist\$list", "$dist\$list.sha256"
    }
}
finally { $packed.Dispose() }

& $Iscc /Qp "/DAppVersion=$version" "/DSource=$app" "$PSScriptRoot\NetTurnstile.iss"
if ($LASTEXITCODE) { throw 'Inno Setup failed.' }

$setup = Get-Item "$dist\NetTurnstile-$version-Setup.exe"
$hash = (Get-FileHash $setup -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content "$setup.sha256" "$hash  $($setup.Name)" -Encoding ascii
'{0}  ({1:N1} MB)' -f $setup.FullName, ($setup.Length / 1MB)
"SHA-256  $hash"
