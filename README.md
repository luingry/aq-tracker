<p align="center">
  <img src="assets/brand/png/aq-tracker-256.png" alt="Agent Quota Tracker logo" width="112" height="112" />
</p>

<h1 align="center">Agent Quota Tracker</h1>

<p align="center">
  <strong>See how much Codex and Claude you have left, without opening anything.</strong><br />
  A small Windows widget with your quotas, when they reset, and what your agents are doing right now.
</p>

<p align="center">
  <a href="https://github.com/luingry/aq-tracker/releases/latest"><img src="https://img.shields.io/github/v/release/luingry/aq-tracker?style=flat-square&label=release&color=63C28F" alt="Latest release" /></a>
  <img src="https://img.shields.io/badge/SwissTechKnife-module-E8743C?style=flat-square" alt="Also a SwissTechKnife module" />
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?style=flat-square&logo=windows&logoColor=white" alt="Windows 10 | 11" />
  <img src="https://img.shields.io/badge/.NET%20Framework-4.8-512BD4?style=flat-square" alt=".NET Framework 4.8" />
  <img src="https://img.shields.io/badge/languages-English%20%7C%20Portugu%C3%AAs-555?style=flat-square" alt="English | Português" />
  <img src="https://img.shields.io/badge/license-MIT-555?style=flat-square" alt="MIT license" />
</p>

<p align="center">
  <a href="https://github.com/luingry/aq-tracker/releases/latest"><b>⬇ Download for Windows</b></a>
  &nbsp;·&nbsp;
  <a href="#how-it-works">How it works</a>
  &nbsp;·&nbsp;
  <a href="#swisstechknife-module">SwissTechKnife module</a>
  &nbsp;·&nbsp;
  <a href="#for-developers">For developers</a>
</p>

<p align="center">
  <img src="assets/screenshots/aq-tracker-detailed.png" alt="Detailed widget: Codex and Claude quotas with their resets and forecast, consumption for today, the week and the month, model ranking and a daily chart" width="360" />
  &nbsp;
  <img src="assets/screenshots/aq-tracker-agents.png" alt="The agents list: Codex and Claude agents with their model, task, status and running time" width="360" />
</p>

<p align="center"><sub>Sample data.</sub></p>

## Why

You are in the middle of something and the agent stops: limit reached, back in three hours. The number that would have warned you was buried in a menu.

Agent Quota Tracker keeps it on your screen, next to your work.

- **Both quotas in one place.** The 5-hour and weekly windows of Codex and Claude, with the time of each reset.
- **Warns you early.** A forecast tells you whether the quota should last until the reset, or when it will run out.
- **Shows who is working.** Every agent and subagent with its task, model and time, and a mark when one finishes. Click to go to it.
- **Knows where it went.** Tokens and estimated cost by day, week and month, by model and by chat (Codex).
- **Small when you want.** A row of gauges that adapts to the agent you are using, or the full panel.
- **Private.** Your history is read on your PC and is not uploaded.

<p align="center">
  <img src="assets/screenshots/aq-tracker-widget.png" alt="Compact widget: four gauges with the Codex and Claude quotas" width="308" />
</p>

## Getting started

1. Download `AqTracker-Setup-<version>.exe` from the [latest release](https://github.com/luingry/aq-tracker/releases/latest) and run it. No administrator rights needed.
2. **Codex** appears on its own if you are signed in to the Codex CLI.
3. For **Claude**, open **Settings** → **Connect Claude** and sign in with your browser.

The interface starts in Portuguese. To change it, open the settings (**Configurações**) and pick English under **Idioma**.

Windows may warn about an unknown publisher, because the installer is not signed: **More info** → **Run anyway**.

## How it works

| You want to… | Do this |
|---|---|
| Switch between the small widget and the full panel | **Detailed mode** |
| See tokens, cost, ranking and the daily chart | Open **Consumption details** in the full panel |
| See the cost of each chat | **Details by chat** |
| See what the agents are doing | Click the number of agents working |
| Go to an agent's chat | Click it in the list |
| Keep the widget above other windows | **Always on top** |
| Make it less visible | **Fade floating widget**, and choose the opacity |
| Keep it by the clock | **Show in notification area** |
| Change colors, theme or currency | **Settings**: light or dark, one color per agent, US$ or R$ |

### What it reads

| Agent | Quota | Activity | Sign-in |
|---|---|---|---|
| **Codex** | 5-hour and weekly, from the Codex CLI | Agents and subagents, with a link to the chat | The one you already have in the Codex CLI |
| **Claude** | 5-hour and 7-day | Open Claude Code sessions and finished work you haven't seen | Its own, optional, in the settings |

Claude's quota is updated every 20 seconds while Claude is working or in use, and once a minute otherwise. If the service asks for fewer requests, the tracker slows down on its own.

## SwissTechKnife module

Agent Quota Tracker is also a module of [SwissTechKnife](https://github.com/luingry/SwissTechKnife), the app that brings small Windows tools together. Open SwissTechKnife → **Modules** → **AQ Tracker** → **Install**.

Your settings and history are copied from the standalone app the first time, and the Claude sign-in is shared by both. From then on SwissTechKnife starts, updates and closes the tracker. The module's page has **Mostrar widget** (show the widget), **Abrir configurações** (open the settings) and **Atualizar agora** (refresh now).

The two never run together: while the standalone app is open, the module waits.

## Where your data lives

- **Settings and Claude sign-in** are in `%APPDATA%\AqTracker`. The sign-in is encrypted by Windows for your user only, and **Disconnect** deletes it.
- **Codex history** is read from `~/.codex` and **Claude activity** from `%USERPROFILE%\.claude\sessions` and `%APPDATA%\Claude\claude-code-sessions`. None of it is uploaded.
- **Online,** the tracker talks to Claude to sign in and read the quota, and to GitHub to look for updates. The Codex quota comes through the Codex CLI. It never reads or changes Claude Code's own credentials.

## Good to know

- Costs are what the same usage would cost through the API. They are an estimate, not your bill.
- Token and cost figures cover only the Codex history on this PC, not your other devices.
- If the Claude sign-in is refused, the tracker keeps it and tries again every 15 minutes.
- Agent Quota Tracker used to be called **Codex Tracker**. Installing over it keeps your settings.

## Requirements

- Windows 11, or Windows 10 22H2. .NET Framework 4.8 is already part of Windows.
- For Codex: the [Codex CLI](https://github.com/openai/codex), signed in.
- For Claude: a Claude account.

## For developers

```powershell
dotnet build .\AqTracker.sln
dotnet run --project .\tests\AqTracker.Tests\AqTracker.Tests.csproj
.\scripts\finalize-build.ps1                    # tests + installer (artifacts\AqTracker-latest.exe)
powershell -File scripts/pack-module.ps1        # SwissTechKnife module package
```

- [Data sources, sign-in, polling and the module](docs/DEVELOPMENT.md)
- [Design](docs/design.md) and [version history](CHANGELOG.md)
- Known problems and their fixes: [ERRORS.md](ERRORS.md)

## License

[MIT](LICENSE)
