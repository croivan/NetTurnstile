<div align="center">

<img src="docs/logo.svg" width="88" alt="">

# NetTurnstile

**See what every program on your computer sends and receives, live. Block what you don't want.**

For Windows and macOS. Blocking works on Windows only.

![Windows 11](https://img.shields.io/badge/Windows%2011-x64-257de0)
![macOS 14 or newer](https://img.shields.io/badge/macOS%2014+-monitoring%20only-5b6470)
![.NET 10](https://img.shields.io/badge/.NET-10-6a4ce2)
![Version 0.8.0](https://img.shields.io/badge/version-0.8.0-e76624)
![MIT license](https://img.shields.io/badge/license-MIT-0a9a4a)
[![CI](https://github.com/croivan/NetTurnstile/actions/workflows/ci.yml/badge.svg)](https://github.com/croivan/NetTurnstile/actions/workflows/ci.yml)
[![Mac](https://github.com/croivan/NetTurnstile/actions/workflows/mac.yml/badge.svg)](https://github.com/croivan/NetTurnstile/actions/workflows/mac.yml)

**[Download for Windows or macOS](https://github.com/croivan/NetTurnstile/releases/latest)** · [How to install](#getting-started)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/apps-dark.png">
  <img src="docs/apps-light.png" width="860" alt="The Activity tab: a live traffic graph above a sortable list of apps, with one app expanded to show its connections">
</picture>

<sub>All screenshots use made-up sample data.</sub>

</div>

## What it does

- **Live traffic.** Download and upload speed, updated every second. Look back over the last minute or the last hour.
- **Per-app activity.** Current speed, today's total and open connections for every program. Sort by any column, search by name, or show only the apps that are active or blocked.
- **Connections.** Open an app to see which servers it talks to, in which country, on which port, and how much it moves.
- **Countries.** See which countries your computer is talking to right now and which apps are doing it.
- **One-click blocking** (Windows). Stop a program, a single address, a range such as `203.0.113.0/24` or a whole country. You can also block a program that isn't running yet.
- **Timed blocks** (Windows). Block something for an hour, a day or a week and it comes back by itself.
- **Usage history.** Daily totals for the last 7, 30 or 90 days, the apps that used the most, and export to CSV.
- **Connection history.** For any app, see which servers it talked to today, yesterday or over the last month: how much, in which country, at which hours and when last.
- **Monthly data limit.** Set a limit and get a warning at 80% and at 100%.
- **New app alerts.** Get notified when a program uses the network for the first time.
- **Update notice.** Tells you when a newer version is out. It never downloads or installs anything by itself.
- **Stays out of the way.** Runs next to the clock or in the menu bar, starts with your computer if you want, and follows your light or dark theme.

### Windows and macOS compared

| | Windows | macOS |
|---|:---:|:---:|
| Live traffic, per app and per connection | ✓ | ✓ |
| Countries | ✓ | ✓ |
| Usage and connection history, CSV export | ✓ | ✓ |
| Monthly limit, new app alerts, update notice | ✓ | ✓ |
| Server names | ✓ | addresses only |
| Blocking apps, addresses and countries | ✓ | – |
| Administrator rights | needed | not needed |

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/countries-dark.png">
  <img src="docs/countries-light.png" alt="The Activity tab listing countries, each with the apps connected there, current speed, number of connections and a Block button">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/usage-dark.png">
  <img src="docs/usage-light.png" alt="The Usage tab: totals for the period, a monthly limit meter, a chart of daily download and upload, and the apps that used the most">
</picture>

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/history-dark.png">
  <img src="docs/history-light.png" alt="The connection history of one app over 7 days: each server with its country, download, upload, the hours of the day it was active and when it was last seen">
</picture>

<table>
<tr>
<td width="50%"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/blocked-dark.png"><img src="docs/blocked-light.png" alt="The Blocked tab, listing an address range, a country and an app whose block ends in 45 minutes, each with an Unblock button"></picture></td>
<td width="50%"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/settings-dark.png"><img src="docs/settings-light.png" alt="The Settings tab with general, display, notification and data options"></picture></td>
</tr>
<tr>
<td align="center">Everything you blocked, in one place</td>
<td align="center">Settings</td>
</tr>
</table>

## Getting started

### On Windows

1. Download **NetTurnstile-…-Setup.exe** from the [latest release](https://github.com/croivan/NetTurnstile/releases/latest).
2. Run it. Windows asks for administrator rights, because NetTurnstile measures traffic per program and changes firewall rules.
3. Start NetTurnstile from the Start menu.

It is made for 64-bit Windows 11. Windows 10 should work too, but hasn't been tested. Everything it needs is in the installer, except WebView2, which Windows 11 already has and Setup checks for.

The installer isn't signed yet, so Windows SmartScreen may show "Windows protected your PC". Choose **More info**, then **Run anyway**. Each release lists the SHA-256 of its installer if you want to check the download.

**Updating:** NetTurnstile shows a button at the top of its window when a newer version is out. The button opens the download page; run the newer Setup from there. It closes the running copy first and keeps your settings, history and blocks.

**Uninstalling:** use *Installed apps* in Windows Settings. Everything you blocked is unblocked and the startup task is removed. Your settings and history stay in `%LOCALAPPDATA%\NetTurnstile`, delete that folder if you don't want them.

### On a Mac

The Mac version shows live traffic, connections, countries, usage and connection history. It needs macOS 14 or newer and runs on Apple silicon and Intel. It asks for no administrator rights.

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/mac-dark.png">
  <img src="docs/mac-light.png" alt="The Activity tab of the Mac version: the same graph and list of apps, without the Blocked tab and the Block buttons, and with addresses instead of server names">
</picture>

1. Download **NetTurnstile-…-Mac.dmg** from the [latest release](https://github.com/croivan/NetTurnstile/releases/latest), open it and drag NetTurnstile to *Applications*.
2. Open it. The app isn't registered with Apple, so macOS refuses the first time. Go to *System Settings → Privacy & Security*, scroll down and choose **Open Anyway**. You only do this once per version.

**Updating:** quit NetTurnstile from its icon in the menu bar, then drag the newer version to *Applications* and replace the old one. Your settings and history stay.

**Uninstalling:** turn off **Open at login** in Settings, quit the app and move it to the Trash. Your settings and history stay in `~/Library/Application Support/NetTurnstile`, delete that folder if you don't want them.

What is different from Windows:

- **No blocking.** macOS lets an app filter other apps' traffic only with a network extension, and that needs a paid Apple developer account.
- **Addresses instead of server names.** macOS doesn't tell other programs which name an address was looked up for.
- **Slightly lower totals.** Traffic is read once a second. What arrives between the last reading and the moment a connection closes isn't counted, and a connection that opens and closes in between is missed.
- A program that uses one UDP socket for many servers shows up as *Several addresses*.

### Building from source

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/croivan/NetTurnstile.git
cd NetTurnstile
dotnet build NetTurnstile.csproj -c Release -o bin/app
.\bin\app\NetTurnstile.exe
```

A copy built this way needs the .NET 10 Desktop Runtime and starts without the country list; choose **Download** in Settings to get it. **Start with Windows** only works from `C:\Program Files\NetTurnstile`: the startup task runs as administrator, so the app only allows it from a folder that other programs can't modify.

The Mac app is built on a Mac with Xcode 26.0:

```bash
dotnet workload install macos
dotnet build Mac/NetTurnstile.Mac.csproj    # for trying it out
Mac/build.sh                                # the disk image, with the country list packed in
```

## Using it

| To do this | Do this |
|---|---|
| Sort the list | Click a column heading. Click again to reverse the order. |
| Find an app | Press `Ctrl+F` and type part of its name or path. |
| See an app's connections | Click its row. |
| See traffic by country | Choose **Countries** above the list. |
| See what an app connected to earlier | On the Usage tab, click the app. Or right-click it on the Activity tab and choose **Connection history**. |
| Block a server from the history | Right-click it, or use its **⋯** button. |
| Block, copy a path or open the file location | Right-click a row, or use its **⋯** button. |
| Block for a limited time | Pick a **Duration** when you confirm the block. The Blocked tab shows when it ends. |
| Block a country | Use **Block** in the Countries list, or right-click a connection that goes there. |
| Switch tabs | `Ctrl+1` to `Ctrl+4`. |
| Change the graph's time span | Use the buttons above the graph. |

On a Mac, use `⌘` instead of `Ctrl`. There is no Blocked tab, so the tabs are `⌘1` to `⌘3`.

Rows stay where they are while the pointer is over the list, so a click never lands on the wrong app.

## How it works

```mermaid
flowchart LR
    K["Windows kernel events<br/>(ETW)"] -->|bytes per process| M["Traffic monitor"]
    N["nettop<br/>(macOS)"] -->|bytes per connection| M
    D["Windows DNS client events"] -->|server names| M
    C[("Country list")] -->|country of an address| M
    C -->|addresses of a country| F
    M -->|every second| U["Interface"]
    U -->|block / unblock| F["Windows Firewall rules"]
    M -->|one file per day| S[("Local files")]
    S -->|history| U
```

- **Measuring.** Windows reports how many bytes each process sends and receives. On a Mac the numbers come from `nettop`, a tool that is part of macOS. NetTurnstile never sees the contents. Traffic that stays inside your computer isn't counted.
- **Blocking.** Each block adds one outbound and one inbound rule to Windows Firewall, in a group called `NetTurnstile`. A country has thousands of address ranges, so its block is spread over several rules. NetTurnstile never touches any other rule. Blocks stay active when the app is closed.
- **Countries.** The installer includes a list of which address ranges belong to which country: [server-country](https://github.com/sapics/ip-location-db) from the ip-location-db project, which is in the public domain. Addresses are looked up on your computer.
- **Your data stays local.** Daily totals, connection history, known apps and settings are stored in `%LOCALAPPDATA%\NetTurnstile`, on a Mac in `~/Library/Application Support/NetTurnstile`. The app doesn't send your traffic data anywhere.
- **Connection history is a record of where your apps went.** That includes the sites your browser opens, private windows too, as names or addresses of servers and not as pages. It is kept as long as usage history, 90 days unless you change it. You can turn it off in Settings, which also deletes what was saved.
- **When it goes online.** Once a day NetTurnstile asks GitHub for the number of the newest version. You can turn that off in Settings. The only other time is when you choose **Update** for the country list, which downloads the current list from GitHub. Neither request contains anything about you or your traffic.

### Safety limits

NetTurnstile refuses to block anything that would cut you off:

- core Windows services, which handle DNS and Remote Desktop
- your PC's own address, your router and your DNS servers. When one of them is inside a country you block, that one address stays reachable.
- very wide address ranges

Blocking a country you are connected from, for example over Remote Desktop, does cut that connection. The confirmation lists the apps that are connected there at that moment.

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

`--quit` and `--cleanup` are for Windows only. On a Mac the program is `/Applications/NetTurnstile.app/Contents/MacOS/NetTurnstile`.

## Good to know

What is said here about blocks and Windows services applies to Windows only.

- Traffic is only counted while NetTurnstile is running, in its window or in the background. Usage totals don't include the time it was closed.
- Programs that use their own encrypted DNS, such as some browsers, may show IP addresses instead of server names.
- Connection history remembers each server per day, with the hours it was active, not every single connection. An app that talks to hundreds of addresses in a day, like file sharing, keeps its largest ones by name and the rest as one entry.
- App blocks are tied to the program's location. If an update moves the program, block it again.
- All Windows services appear as one entry.
- A timed block is ended by NetTurnstile itself. If the app isn't running at that moment, the block ends the next time it starts.
- A country is where an address is registered or hosted, which is not always where the company behind it sits. Large services answer from servers in many countries, so blocking one country rarely blocks a whole service.
- The country list goes out of date slowly. Update it in Settings now and then; country blocks are rebuilt from the new list.
- A program that runs for only a moment can show up as *Unknown app*, because it is gone before the system can say which one it was.
- The monthly limit counts calendar months.

## Roadmap

- [x] Usage history by day, with CSV export
- [x] Monthly data limit with a warning
- [x] Show the country of each connection, and block whole countries
- [x] Timed blocks
- [x] Installer
- [x] Tell you when a newer version is available
- [x] Connection history for each app
- [x] macOS version for monitoring
- [ ] Blocking on macOS

## Project layout

| Path | Contents |
|---|---|
| `Core` | Traffic totals, usage and connection history, the country list, settings and the interfaces each platform implements |
| `Windows` | Event capture, app details, firewall and startup |
| `Mac` | The Mac app: window, menu bar icon, reading `nettop`, app details, and the script that builds the disk image |
| `ui` | The interface, a single HTML page shown through WebView2 on Windows and WebKit on macOS |
| `installer` | The Inno Setup script and the script that builds Setup |
| `tests` | Unit tests, and UI tests that drive the real window |
| `docs` | Images for this page |

After changing the interface, refresh the screenshots with `node docs/screenshots.mjs` (needs Node.js and Microsoft Edge).

## Testing

The unit tests need only the .NET 10 SDK. They cover the logic that needs no window and no firewall: totals and rates, the change of day, usage and connection history, the country list, the text of firewall rules and which addresses are refused. They run on every push and pull request.

```powershell
dotnet test tests/NetTurnstile.Tests
```

The UI tests click through the real window of a Debug build and check what it does to Windows. They need [Node.js](https://nodejs.org/) 22 or newer and are run by hand:

```powershell
dotnet build
.\tests\ui\run.ps1                             # the check for new versions; no administrator rights needed
.\tests\ui\run.ps1 -Suites blocking,history    # real firewall rules and real traffic; from an elevated prompt
```

The elevated suites take about ten minutes. They stop a running NetTurnstile and start it again afterwards, and they set your own blocks aside and put them back, so that only rules a test created are ever removed. `Get-Help .\tests\ui\run.ps1` has the details.

The Mac app has a test of its own. It measures a real download, then clicks through the window. GitHub runs it on every push and pull request; on your own Mac:

```bash
dotnet build Mac/NetTurnstile.Mac.csproj && tests/mac/run.sh
```

## Making a release

1. Set the new `<Version>` in `NetTurnstile.csproj` and the version badge at the top of this page, then commit and push.
2. Push a tag: the version with a `v` in front, because that is what installed copies compare their own version with.

   ```powershell
   git tag v0.8.0
   git push origin v0.8.0
   ```

   GitHub then runs the unit tests, builds Setup and the Mac disk image with the country list of that day packed in, and puts them with their `.sha256` files into a draft release.
3. Download Setup and the disk image from the draft, install them over your own copies and check that they start.
4. Publish the draft on the [releases page](https://github.com/croivan/NetTurnstile/releases).

To build Setup on your own PC instead, install [Inno Setup](https://jrsoftware.org/isinfo.php) and run `.\installer\build.ps1`. The result ends up in `dist`.

## License

NetTurnstile is released under the [MIT License](LICENSE).

The country list comes from [ip-location-db](https://github.com/sapics/ip-location-db) and is in the public domain. The installer also contains the .NET runtime, which Microsoft publishes under the MIT License.
