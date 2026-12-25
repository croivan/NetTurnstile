<div align="center">

<img src="docs/logo.svg" width="88" alt="">

# NetTurnstile

**See what every program on your PC sends and receives, live. Block what you don't want.**

![Windows 11](https://img.shields.io/badge/Windows%2011-x64-257de0)
![.NET 10](https://img.shields.io/badge/.NET-10-6a4ce2)
![Version 0.3.0](https://img.shields.io/badge/version-0.3.0-e76624)

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/apps-dark.png">
  <img src="docs/apps-light.png" width="860" alt="NetTurnstile showing a live traffic graph and a list of apps, with one app expanded to show its connections">
</picture>

<sub>All screenshots use made-up sample data.</sub>

</div>

## What it does

- **Live traffic.** Download and upload for the last five minutes, updated every second.
- **Per-app usage.** Current speed and today's total for every program.
- **Connections.** Open an app to see which servers it talks to, on which port, and how much it moves.
- **One-click blocking.** Stop a program, a single address or a whole range such as `203.0.113.0/24`.
- **New app alerts.** Get notified when a program uses the network for the first time.
- **Stays out of the way.** Runs next to the clock, starts with Windows if you want, and follows your light or dark theme.

<table>
<tr>
<td width="50%"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/blocked-dark.png"><img src="docs/blocked-light.png" alt="The Blocked tab, listing one app and two addresses with Unblock buttons"></picture></td>
<td width="50%"><picture><source media="(prefers-color-scheme: dark)" srcset="docs/settings-dark.png"><img src="docs/settings-light.png" alt="The Settings tab with theme, startup, background, notification and unit options"></picture></td>
</tr>
<tr>
<td align="center">Everything you blocked, in one place</td>
<td align="center">Settings</td>
</tr>
</table>

## Getting started

There is no installer yet, so you build it from source. You need the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0).

```powershell
git clone https://github.com/croivan/NetTurnstile.git
cd NetTurnstile
dotnet build NetTurnstile.csproj -c Release -o bin/app
.\bin\app\NetTurnstile.exe
```

Windows asks for administrator rights at launch. NetTurnstile needs them to measure traffic per program and to change firewall rules.

To use **Start with Windows**, copy the contents of `bin\app` to `C:\Program Files\NetTurnstile` and run it from there. The startup task runs as administrator, so the app only allows it from a folder that other programs can't modify.

A PC that only runs the built app needs the .NET 10 Desktop Runtime and WebView2, which is part of Windows 11.

## How it works

```mermaid
flowchart LR
    K["Windows kernel events<br/>(ETW)"] -->|bytes per process| M["Traffic monitor"]
    D["Windows DNS client events"] -->|server names| M
    M -->|every second| U["Interface"]
    U -->|block / unblock| F["Windows Firewall rules"]
    M -->|today's totals| S[("Local files")]
```

- **Measuring.** Windows reports how many bytes each process sends and receives. NetTurnstile never sees the contents. Traffic that stays inside your PC isn't counted.
- **Blocking.** Each block adds one outbound and one inbound rule to Windows Firewall, in a group called `NetTurnstile`. It never touches any other rule. Blocks stay active when the app is closed.
- **Your data stays local.** Totals, known apps and settings are stored in `%LOCALAPPDATA%\NetTurnstile`. The app doesn't send your traffic data anywhere.

### Safety limits

NetTurnstile refuses to block anything that would cut you off:

- core Windows services, which handle DNS and Remote Desktop
- your PC's own address, your router and your DNS servers
- very wide address ranges

If you ever need to remove every block without the app, run this in PowerShell as administrator:

```powershell
Remove-NetFirewallRule -Group NetTurnstile
```

## Good to know

- Traffic is only measured while NetTurnstile is running, in its window or in the background.
- Programs that use their own encrypted DNS, such as some browsers, may show IP addresses instead of server names.
- App blocks are tied to the program's location. If an update moves the program, block it again.
- All Windows services appear as one entry.

## Roadmap

- [ ] Usage history by day, week and month
- [ ] Show the country of each connection, and block whole countries
- [ ] Timed blocks, for an hour or overnight
- [ ] Monthly data limit with a warning
- [ ] Installer
- [ ] macOS version, starting with monitoring

## Project layout

| Path | Contents |
|---|---|
| `Core` | Traffic totals, settings and the interfaces each platform implements |
| `Windows` | Event capture, app details, firewall and startup |
| `ui` | The interface, a single HTML page shown through WebView2 |
| `docs` | Images for this page |

To check the measurements without opening a window, record 15 seconds of traffic to a file from an administrator terminal:

```powershell
.\bin\app\NetTurnstile.exe --selftest result.json 15
```

After changing the interface, refresh the screenshots with `node docs/screenshots.mjs` (needs Node.js and Microsoft Edge).
