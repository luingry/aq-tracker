# Development

## Build and test

```powershell
dotnet build .\AqTracker.sln
dotnet run --project .\tests\AqTracker.Tests\AqTracker.Tests.csproj
.\scripts\finalize-build.ps1
```

`finalize-build.ps1` runs the tests, builds the installer and copies it to `artifacts\AqTracker-latest.exe`. The version is [VERSION](../VERSION); versioning and release rules are in [AGENTS.md](../AGENTS.md).

## Data sources

**Codex.** The quota comes from the local Codex CLI app-server. Tokens, model ranking, charts and costs are reconstructed from the local history in `~/.codex`, so they cover only this Windows machine. Costs are estimated API equivalents, not Codex billing.

**Claude activity.** Read from live interactive registrations in `%USERPROFILE%\.claude\sessions` and optional session-specific desktop metadata in `%APPDATA%\Claude\claude-code-sessions`. Dead registrations and malformed JSON are ignored. A process disappearing does not create an unread completion. Confirmed session focus after completion, reactivation, a row click or marking all read clears it. Clicking a row marks its completion read and brings an available Claude desktop window forward.

**Compact display.** Foreground apps, active work and unread completions engage each profile. With both engaged, Codex is on the left and Claude on the right. With neither engaged and the widget focused, the last profile stays visible (Codex is the initial one). Without a Codex quota to show (signed out, app-server unavailable), unread completions alone do not engage Codex on the gauges, and the fallback is Claude when it has data.

## Claude sign-in

The tracker never reads or writes Claude Code's credential file. It obtains its own OAuth tokens using PKCE, through a browser callback or the manual `code#state` flow, and validates the login state.

- Tokens are encrypted with Windows DPAPI for the current user in `%APPDATA%\AqTracker\claude-tokens.dat`. Writes and refresh-token rotation are atomic.
- Only `400`/`401` from the token endpoint count as a rejection. A rejected sign-in is kept and retried every 15 minutes; a refresh token already rotated on disk by the other mode is adopted.
- **Disconnect** deletes the tokens and the cached quota.
- Only OAuth requests and authenticated quota requests go to Claude/Anthropic endpoints. Tokens, authorization codes and headers are never written to logs.

## Claude quota polling

- Every 20 seconds while Claude is working or in use, every 60 seconds otherwise.
- Rate limiting and server failures slow it down, up to 2 minutes between attempts. A `Retry-After` from the server is followed up to 15 minutes.
- `claude-quota.json` stores the latest snapshot. A reading older than 3 minutes is shown as out of date.
- The profile can be turned off in the settings without changing the Codex analytics.

The intervals are constants in `src/AqTracker.Core/ClaudeUsageClient.cs`.

## Migration from Codex Tracker

The project was renamed when it stopped being Codex-only. Existing installs upgrade in place: the installer moves the app to `%LOCALAPPDATA%\Programs\Agent Quota Tracker`, and the app moves the settings from `%APPDATA%\CodexTracker` to `%APPDATA%\AqTracker` on first start.

## SwissTechKnife module

`src/AqTracker.Module` packages the tracker as a [SwissTechKnife](https://github.com/luingry/SwissTechKnife) module (`aq-tracker`, activation `startup`). The module is a thin supervisor: it runs the regular app in its own process (`AqTracker.Hosted.exe --hosted --parent <host pid> --data <module data folder>`), so its widget window, SQLite, System.Text.Json 8 and the Codex app-server never share the host's UI thread, assemblies or crashes. The module page shows the status and **Mostrar widget**, **Abrir configurações** and **Atualizar agora**, which replace the tray menu.

Hosted mode differences:

- Settings, the Claude quota cache and the quota history live in the module's data folder, copied once from `%APPDATA%\AqTracker` on first run. The standalone folder is never modified.
- The Claude sign-in is not copied: both modes use the same `claude-tokens.dat`. That is safe because the shared mutex keeps them from running together, and refresh-token rotation never invalidates a second copy. Switching modes keeps the connection; disconnecting in either one signs both out.
- No tray icon, update check/install or Run-key auto-start: the host owns them.
- It exits with the host or when the module is disabled (named exit event).
- Logs and the analytics cache stay in `%LOCALAPPDATA%\AqTracker`.
- The single-instance mutex is per user and shared, so standalone and hosted never poll together: while a standalone tracker runs, the module waits and takes over when it exits.
- The module restarts the app after a crash, at most 3 times a minute.

```powershell
powershell -File scripts/pack-module.ps1   # artifacts\aq-tracker-<VERSION>.zip + sha256/size
```

The module version is `VERSION`, stamped into the packaged `module.json`. `src/AqTracker.Module/lib/SwissTechKnife.Sdk.dll` is a compile-only reference copied from a SwissTechKnife build; it is never packaged.

The release workflow builds the package and attaches it to the app release: `https://github.com/luingry/aq-tracker/releases/download/v<VERSION>/aq-tracker-<VERSION>.zip` (sha256 and size are in the workflow run summary). The host's catalog sync publishes it. Every repack changes the hash (zip timestamps), so the catalog uses the hash of the released zip, never of a local build.
