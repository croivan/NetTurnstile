<#
.SYNOPSIS
  Runs the UI tests: scripts that drive the real window of a Debug build.

.DESCRIPTION
  Three suites, named in -Suites and separated by commas:

    update    The check for new versions. Needs no administrator rights. The app runs as a "test copy" that
              does not measure traffic, next to an installed NetTurnstile, which is left alone.
    history   Connection history, with real traffic. Needs an elevated prompt.
    blocking  Blocks of apps, addresses and countries, with real firewall rules. Needs an elevated prompt.
              Blocks a university web site in Iceland and a copy of curl for a few seconds each.

  What the two elevated suites do to this PC, and undo again:
    - Only one copy of the app can measure traffic, so a running NetTurnstile is asked to quit and is
      started again at the end.
    - Blocks you already have are set aside first: they keep blocking, but the copy under test does not
      see them. Afterwards they are put back and compared with how they were.
    - Of the firewall rules, only the ones a test created are removed.

  Settings and history of the copy under test live in a folder of their own in %TEMP%, never in yours.
  Needs Node 22 or newer, and a Debug build: dotnet build

.EXAMPLE
  .\tests\ui\run.ps1

.EXAMPLE
  .\tests\ui\run.ps1 -Suites blocking,history
#>
param(
    [string]$Suites = 'update',
    # The Debug build to test.
    [string]$Exe,
    # A country list for the history suite. Without one it uses the installed app's or the last one the blocking suite downloaded.
    [string]$Countries
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path (Split-Path $PSScriptRoot)
if (-not $Exe) { $Exe = "$repo\bin\Debug\net10.0-windows\NetTurnstile.exe" }
if (-not (Test-Path $Exe)) { throw "No Debug build at $Exe. Run 'dotnet build' first, or pass -Exe." }
$node = (Get-Command node -ErrorAction SilentlyContinue).Source
if (-not $node) { throw 'Node was not found. The UI tests need Node 22 or newer.' }

$plans = @{
    # Each run is "phase" or "phase:keep"; with "keep" the app starts with the data folder the previous run left.
    update   = @{ Elevated = $false; Runs = 'main', 'off:keep', 'recent:keep', 'old:keep', 'real' }
    history  = @{ Elevated = $true; Runs = 'main', 'restart:keep' }
    blocking = @{ Elevated = $true; Runs = , 'main' }
}
$wanted = @($Suites.Split(',') | ForEach-Object { $_.Trim() } | Where-Object { $_ })
foreach ($name in $wanted) { if (-not $plans.ContainsKey($name)) { throw "Unknown suite '$name'. There are: $($plans.Keys -join ', ')." } }
$elevated = (New-Object Security.Principal.WindowsPrincipal ([Security.Principal.WindowsIdentity]::GetCurrent())).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $elevated -and ($wanted | Where-Object { $plans[$_].Elevated })) { throw 'The history and blocking suites need an elevated prompt. Nothing was started or changed.' }

$port = 9333
$work = Join-Path ([IO.Path]::GetTempPath()) 'NetTurnstile-uitest'
$data = "$work\data"
$settings = "$data\settings.json"
$lastList = "$work\countries.csv.gz"
# The tests need a program of their own to watch and to block: a copy of the curl that comes with Windows.
$curl = "$work\bin\nt-curl-test.exe"
New-Item -ItemType Directory "$work\bin" -Force | Out-Null
Copy-Item "$env:SystemRoot\System32\curl.exe" $curl -Force
$script:failed = 0

function Invoke-Suite([string]$name) {
    foreach ($run in $plans[$name].Runs) {
        $phase, $keep = $run.Split(':')
        "== $name, $phase"
        if (-not $keep) {
            # The window's browser processes let go of their files a moment after the app has closed.
            foreach ($try in 1..40) {
                try { if (Test-Path $data) { Remove-Item $data -Recurse -Force }; break }
                catch { if ($try -eq 40) { throw }; Start-Sleep -Milliseconds 500 }
            }
            New-Item -ItemType Directory $data -Force | Out-Null
            if ($name -eq 'history') {
                $list = $Countries, "$env:ProgramFiles\NetTurnstile\countries.csv.gz", $lastList | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
                if ($list) { Copy-Item $list $data } else { 'no country list found: the country of a server will not be checked' }
            }
        }
        elseif ($name -eq 'update') {
            # What the next start should find: the check switched off, done an hour ago, or done two days ago.
            $s = Get-Content $settings -Raw | ConvertFrom-Json
            $s.UpdateSeen = '9.9.9'
            $s.CheckUpdates = $phase -ne 'off'
            $s.UpdateChecked = switch ($phase) { 'off' { $null } 'recent' { [DateTime]::UtcNow.AddHours(-1).ToString('o') } 'old' { [DateTime]::UtcNow.AddDays(-2).ToString('o') } }
            $s | ConvertTo-Json -Compress | Set-Content $settings
        }
        # The phase "real" asks GitHub itself; every other one asks the server inside update.mjs.
        if ($name -eq 'update' -and $phase -ne 'real') { $env:NETTURNSTILE_UPDATE_URL = 'http://127.0.0.1:9444/latest' }
        else { Remove-Item Env:NETTURNSTILE_UPDATE_URL -ErrorAction SilentlyContinue }

        $copy = Start-Process $Exe -ArgumentList '--data', "`"$data`"" -PassThru
        $up = $false
        foreach ($i in 1..60) { try { Invoke-RestMethod "http://127.0.0.1:$port/json" -TimeoutSec 2 | Out-Null; $up = $true; break } catch { Start-Sleep -Milliseconds 500 } }
        if ($up) {
            & $node "$PSScriptRoot\$name.mjs" --port $port --data $data --curl $curl --phase $phase
            if ($LASTEXITCODE) { $script:failed++ }
        }
        else { "the app did not open its window (already exited: $($copy.HasExited))"; $script:failed++ }
        Start-Process $Exe -ArgumentList '--quit' -Wait
        if (-not $copy.WaitForExit(15000)) { $copy.Kill(); 'the app did not close by itself and was stopped' }
        if (Test-Path "$data\countries.csv.gz") { Copy-Item "$data\countries.csv.gz" $lastList -Force }
    }
}

$env:NETTURNSTILE_DEBUG_PORT = "$port"
try {
    # --- without administrator rights: a test copy next to whatever is installed
    $plain = @($wanted | Where-Object { -not $plans[$_].Elevated })
    if ($plain) {
        $env:NETTURNSTILE_TEST_COPY = '1'
        $env:__COMPAT_LAYER = 'RunAsInvoker' # start without asking for administrator rights
        try { foreach ($name in $plain) { Invoke-Suite $name } }
        finally { Remove-Item Env:NETTURNSTILE_TEST_COPY, Env:__COMPAT_LAYER -ErrorAction SilentlyContinue }
    }

    # --- elevated: the copy under test measures and blocks for real
    $full = @($wanted | Where-Object { $plans[$_].Elevated })
    if ($full) {
        $policy = New-Object -ComObject HNetCfg.FwPolicy2
        $mine = @($policy.Rules | Where-Object { $_.Grouping -eq 'NetTurnstile' })
        $before = @($mine | ForEach-Object { "$($_.Name)|$($_.Description)|$($_.Enabled)" } | Sort-Object)
        $names = @($mine | ForEach-Object Name)
        $installed = "$env:ProgramFiles\NetTurnstile\NetTurnstile.exe"
        $running = @(Get-Process NetTurnstile -ErrorAction SilentlyContinue)
        $restart = [bool]($running | Where-Object { $_.Path -eq $installed })
        try {
            foreach ($rule in $mine) { $rule.Grouping = 'NetTurnstile parked' }
            "set aside $($mine.Count) firewall rule(s) of your own blocks"
            if ($running) {
                Start-Process $Exe -ArgumentList '--quit' -Wait
                "asked the running NetTurnstile to quit$(if ($restart) { '; it is started again at the end' })"
            }
            foreach ($name in $full) { Invoke-Suite $name }
        }
        finally {
            $left = @($policy.Rules | Where-Object { $_.Grouping -eq 'NetTurnstile' -and $names -notcontains $_.Name } | ForEach-Object Name)
            foreach ($name in $left) { $policy.Rules.Remove($name) }
            if ($left) { "removed $($left.Count) rule(s) a test left behind: $($left -join ', ')"; $script:failed++ }
            foreach ($rule in @($policy.Rules | Where-Object { $_.Grouping -eq 'NetTurnstile parked' })) { $rule.Grouping = 'NetTurnstile' }
            $now = @($policy.Rules | Where-Object { $_.Grouping -eq 'NetTurnstile' } | ForEach-Object { "$($_.Name)|$($_.Description)|$($_.Enabled)" } | Sort-Object)
            if (($now -join ';') -eq ($before -join ';')) { "your own blocks are back as they were ($($now.Count) rule(s))" }
            else { "YOUR OWN BLOCKS DIFFER FROM BEFORE. Before:`n$($before -join "`n")`nNow:`n$($now -join "`n")"; $script:failed++ }
            if ($restart) { Start-Process $installed -ArgumentList '--tray'; 'started the installed NetTurnstile again' }
        }
    }
}
finally { Remove-Item Env:NETTURNSTILE_DEBUG_PORT, Env:NETTURNSTILE_UPDATE_URL -ErrorAction SilentlyContinue }

if ($script:failed) { "`nFAILED: $script:failed run(s) had failures."; exit 1 }
"`nAll runs passed."
