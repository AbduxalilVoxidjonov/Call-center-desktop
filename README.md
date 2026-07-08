# CallSentry Desktop

Windows desktop client for CallSentry: a GSM-to-VoIP gateway (e.g. GoIP) registers to
this app over SIP, calls are tracked/recorded, and everything syncs with the existing
CRM backend over the same WebSocket + REST contract the production Android app uses.

## Build

Requires the .NET 8 SDK (or newer, multi-targeting works) on Windows.

```powershell
dotnet restore src\CallSentry.App\CallSentry.App.csproj
dotnet build src\CallSentry.App\CallSentry.App.csproj -c Release
```

## Diagnostics: headless UI snapshot tool

`CallSentry.exe --snapshot` renders every window/view to PNG files under a
`snapshots\` folder next to the exe, entirely off-screen (no visible window, no
interactive desktop session needed) — useful for catching layout/theming bugs in
environments without an attached display. Not part of the normal app flow.

## Publish a single-file .exe

```powershell
dotnet publish src\CallSentry.App\CallSentry.App.csproj -c Release -r win-x64 `
    --self-contained true -p:PublishSingleFile=true -o publish
```

Output: `publish\CallSentry.exe` (~75 MB, self-contained — no .NET runtime needs to be
installed on the target machine). Just run it; no admin rights required.

## Installer

An Inno Setup script is at `Installer\CallSentrySetup.iss` (requires
[Inno Setup 6](https://jrsoftware.org/isinfo.php) — not installed in this environment,
so it hasn't been compiled here). After publishing:

```powershell
iscc Installer\CallSentrySetup.iss
```

Produces `Installer\Output\CallSentrySetup-1.0.0.exe` — a per-user installer (no admin
rights needed) with optional "start with Windows" and desktop-shortcut tasks.

## Running it

1. First launch shows the Login window: Server URL, Login, Parol.
2. On success, the main window (Dashboard / Tarix / Sozlamalar) opens and the app
   also lives in the system tray — closing the window minimizes to tray, it keeps
   running in the background. The tray icon's "Chiqish" menu item is what actually
   exits the process.
3. Go to **Sozlamalar > GSM shlyuz** and enter the gateway's host/ports/SMS
   credentials, then point the gateway's SIP registration at
   `<this PC's LAN IP>:5060` (or whatever port you set in Settings).
4. Call history, recordings (`%LOCALAPPDATA%\CallSentry\call_recordings\`), config
   (`config.json`), encrypted secrets (`secrets.dat`), the local database
   (`callsentry.db`) and logs (`logs\`) all live under `%LOCALAPPDATA%\CallSentry\`.

## Architecture

```
CallSentry.exe (single self-contained process)
 ├─ Program.cs — composition root: Generic Host (DI) + WPF Application, no App.xaml
 ├─ Services/Sip        — SIPSorcery-based SIP registrar + UAS/UAC, G.711 codec, WAV recording
 ├─ Services/Networking — REST ApiClient + WebSocketClient (reconnect/heartbeat, matches
 │                        the Android app's protocol exactly)
 ├─ Services/Sync       — CallSyncOrchestrator (SIP call events -> local DB + outbox) and
 │                        OfflineQueueService (background retry loop, metadata->audio->events)
 ├─ Services/Sms        — GoIP-style HTTP SMS gateway client
 ├─ Services/Commands   — routes server-pushed WS commands (dial/logout/config_update/send_sms)
 ├─ Services/Security    — DPAPI-encrypted secrets + plain JSON config
 ├─ Services/Data        — SQLite call history + outbox (Microsoft.Data.Sqlite)
 └─ Views/ViewModels/Themes/Converters — WPF UI (Login, Dashboard, History, Settings), hand-rolled
    Fluent-ish styling matching the approved color tokens (light/dark), no third-party UI package
```

## Deliberate deviations from the original spec — read before deploying

- **Not a literal Windows Service.** A real Session-0 Windows Service cannot show a
  tray icon or any UI (session isolation) — that would require splitting this into a
  headless service + a separate per-user tray client talking over a named pipe/IPC,
  roughly doubling the engineering scope. Instead, this is a normal per-user desktop
  app that registers itself in `HKCU\...\Run` (Settings > Xizmat >
  "Windows bilan avtomatik ishga tushirish") and minimizes to tray — functionally
  equivalent for a single-agent desktop use case, just without the Session-0
  guarantee. If true unattended/multi-user service behavior becomes a hard
  requirement, this is the first thing to revisit.
- **GoIP SMS HTTP API is unverified against real hardware** (`Services/Sms/GoIpSmsGatewayClient.cs`).
  The URL shape is a commonly-documented pattern; exact path/params vary by gateway
  model/firmware. It's isolated behind `ISmsGatewayClient` and one `const` template
  string specifically so it's a one-line fix once real hardware is available to test
  against.
- **SIP registrar has no authentication (v1).** The app accepts REGISTER from any
  sender on the configured port with no digest challenge — fine on a trusted LAN
  segment with the gateway, but add SIP digest auth or an IP allowlist
  (`Services/Sip/SipGatewayService.cs`) before exposing the listening port beyond a
  trusted network.
- **Untested against a real GSM gateway.** No physical GoIP/Dinstar/Yeastar hardware
  was available in this environment. The SIP dialog/RTP logic was built directly
  against SIPSorcery 8.0.11's actual compiled API (verified via reflection, not just
  docs) and compiles/runs cleanly, but REGISTER/INVITE/BYE interop with a live gateway
  has not been exercised end-to-end. Budget time for this the first time real
  hardware is connected.
- **A few Dashboard/Settings buttons are wired to observable state only, not real
  actions yet**, each marked `// TODO` in source: "Xizmatni yoqish/o'chirish" and
  "Hozir sinxronlash" (Dashboard), "Qayta ishga tushirish" (Settings > Xizmat). The
  core pipeline (SIP call -> local DB -> outbox -> REST sync, WS commands, offline
  retry, History "Qayta yuborish") is fully wired and functional; these three are
  secondary convenience actions that only flip UI state today.
- **Multi-line/multi-agent gateways** (spec open question #2) are out of scope for
  v1 — the app registers and handles exactly one SIP line/call at a time
  (`ISipGatewayService.CurrentCall` is a single slot).
- **Contact name resolution** (spec open question #3) isn't implemented — `ContactName`
  is left null unless the backend fills it in; there's no local contacts source on
  a Windows PC equivalent to the Android app's phone contacts.

## Smoke test performed

Built and published successfully (0 errors, 0 warnings). Launched the published
`.exe` in this environment: it initializes the SQLite database, binds the SIP
listener on UDP 5060, and reaches the Login window without throwing (confirmed via
the log file: `%LOCALAPPDATA%\CallSentry\logs\log-*.txt`). This sandbox has no
attached interactive desktop session, so the window's on-screen rendering could not
be visually confirmed here — run the published exe yourself to check the UI layout
and complete a real login against your CRM backend and SIP gateway.
