<div align="center">

<img src="docs/logo.svg" width="88" alt="">

# NetTurnstile

**See what every program on your PC sends and receives, live. Block what you don't want.**

![Windows 11](https://img.shields.io/badge/Windows%2011-x64-257de0)
![.NET 10](https://img.shields.io/badge/.NET-10-6a4ce2)
![Version 0.4.0](https://img.shields.io/badge/version-0.4.0-e76624)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/apps-dark.png">
  <img src="docs/apps-light.png" width="860" alt="The Activity tab: a live traffic graph above a sortable list of apps, with one app expanded to show its connections">
</picture>

<sub>All screenshots use made-up sample data.</sub>

</div>

## What it does

- **Live traffic.** Download and upload speed, updated every second. Look back over the last minute or the last hour.
- **Per-app activity.** Current speed, today's total and open connections for every program. Sort by any column, search by name, or show only the apps that are active or blocked.
- **Connections.** Open an app to see which servers it talks to, on which port, and how much it moves.
- **One-click blocking.** Stop a program, a single address or a whole range such as `203.0.113.0/24`. You can also block a program that isn't running yet.
- **Usage history.** Daily totals for the last 7, 30 or 90 days, the apps that used the most, and export to CSV.
- **Monthly data limit.** Set a limit and get a warning at 80% and at 100%.
- **New app alerts.** Get notified when a program uses the network for the first time.
- **Stays out of the way.** Runs next to the clock, starts with Windows if you want, and follows your light or dark theme.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/usage-dark.png">
  <img src="docs/usage-light.png" alt="The Usage tab: totals for the period, a monthly limit meter, a chart of daily download and upload, and the apps that used the most">
</picture>

<table>
<tr>
<td width="50%"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/blocked-dark.png"><img src="docs/blocked-light.png" alt="The Blocked tab, listing one app and two addresses with Unblock buttons"></picture></td>
<td width="50%"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/settings-dark.png"><img src="docs/settings-light.png" alt="The Settings tab with general, display, notification and data options"></picture></td>
</tr>
<tr>
<td align="center">Everything you blocked, in one place</td>
<td align="center">Settings</td>
</tr>
</table>

## Getting started

1. Download **NetTurnstile-…-Setup.exe** from the [latest release](https://github.com/croivan/NetTurnstile/releases/latest).
2. Run it. Windows asks for administrator rights, because NetTurnstile measures traffic per program and changes firewall rules.
3. Start NetTurnstile from the Start menu.

It is made for 64-bit Windows 11. Windows 10 should work too, but hasn't been tested. Everything it needs is in the installer, except WebView2, which Windows 11 already has and Setup checks for.

The installer isn't signed yet, so Windows SmartScreen may show "Windows protected your PC". Choose **More info**, then **Run anyway**. Each release lists the SHA-256 of its installer if you want to check the download.

**Updating:** run the newer Setup. It closes the running copy first and keeps your settings, history and blocks.

**Uninstalling:** use *Installed apps* in Windows Settings. Everything you blocked is unblocked and the startup task is removed. Your settings and history stay in `%LOCALAPPDATA%\NetTurnstile`, delete that folder if you don't want them.

### Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/croivan/NetTurnstile.git
cd NetTurnstile
dotnet build NetTurnstile.csproj -c Release -o bin/app
.\bin\app\NetTurnstile.exe
```

A copy built this way needs the .NET 10 Desktop Runtime. **Start with Windows** only works from `C:\Program Files\NetTurnstile`: the startup task runs as administrator, so the app only allows it from a folder that other programs can't modify.

## Using it

| To do this | Do this |
|---|---|
| Sort the list | Click a column heading. Click again to reverse the order. |
| Find an app | Press `Ctrl+F` and type part of its name or path. |
| See an app's connections | Click its row. |
| Block, copy a path or open the file location | Right-click a row, or use its **⋯** button. |
| Switch tabs | `Ctrl+1` to `Ctrl+4`. |
| Change the graph's time span | Use the buttons above the graph. |

Rows stay where they are while the pointer is over the list, so a click never lands on the wrong app.

## How it works

```mermaid
flowchart LR
    K["Windows kernel events<br/>(ETW)"] -->|bytes per process| M["Traffic monitor"]
    D["Windows DNS client events"] -->|server names| M
    M -->|every second| U["Interface"]
    U -->|block / unblock| F["Windows Firewall rules"]
    M -->|one file per day| S[("Local files")]
    S -->|history| U
```

- **Measuring.** Windows reports how many bytes each process sends and receives. NetTurnstile never sees the contents. Traffic that stays inside your PC isn't counted.
- **Blocking.** Each block adds one outbound and one inbound rule to Windows Firewall, in a group called `NetTurnstile`. It never touches any other rule. Blocks stay active when the app is closed.
- **Your data stays local.** Daily totals, known apps and settings are stored in `%LOCALAPPDATA%\NetTurnstile`. The app doesn't send your traffic data anywhere.

### Safety limits

NetTurnstile refuses to block anything that would cut you off:

- core Windows services, which handle DNS and Remote Desktop
- your PC's own address, your router and your DNS servers
- very wide address ranges

If you ever need to remove every block without the app, run this in PowerShell as administrator:

```powershell
Remove-NetFirewallRule -Group NetTurnstile
```

## Command line

| Option | What it does |
|---|---|
| `--tray` | Starts as an icon next to the clock, without opening the window. |
| `--quit` | Asks the running copy to save and exit, and waits until it has. Use it before replacing the files. |
| `--export <file.csv>` | Writes the saved usage history to a CSV file without opening a window. |
| `--data <folder>` | Keeps settings and history in another folder. Blocks are shared, because they live in Windows Firewall. |
| `--selftest <file.json> <seconds>` | Records traffic for the given time and writes what it measured. |
| `--cleanup` | Removes every block and the startup task. The uninstaller runs this. |

## Good to know

- Traffic is only counted while NetTurnstile is running, in its window or in the background. Usage totals don't include the time it was closed.
- Programs that use their own encrypted DNS, such as some browsers, may show IP addresses instead of server names.
- App blocks are tied to the program's location. If an update moves the program, block it again.
- All Windows services appear as one entry.
- The monthly limit counts calendar months.

## Roadmap

- [x] Usage history by day, with CSV export
- [x] Monthly data limit with a warning
- [ ] Show the country of each connection, and block whole countries
- [ ] Timed blocks, for an hour or overnight
- [x] Installer
- [ ] macOS version, starting with monitoring

## Project layout

| Path | Contents |
|---|---|
| `Core` | Traffic totals, usage history, settings and the interfaces each platform implements |
| `Windows` | Event capture, app details, firewall and startup |
| `ui` | The interface, a single HTML page shown through WebView2 |
| `installer` | The Inno Setup script and the script that builds Setup |
| `docs` | Images for this page |

After changing the interface, refresh the screenshots with `node docs/screenshots.mjs` (needs Node.js and Microsoft Edge).

## Making a release

You need [Inno Setup](https://jrsoftware.org/isinfo.php) and the [GitHub CLI](https://cli.github.com/).

1. Set the new `<Version>` in `NetTurnstile.csproj` and the version badge at the top of this page, then commit and push.
2. Build the installer. It ends up in `dist`, next to a `.sha256` file:

   ```powershell
   .\installer\build.ps1
   ```

3. Install it over your own copy and check that it starts.
4. Publish it. This creates the tag and the release page:

   ```powershell
   gh release create v0.4.0 (Get-Item dist\*-Setup.exe, dist\*.sha256) --title "NetTurnstile 0.4.0" --generate-notes
   ```
