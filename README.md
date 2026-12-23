# KeyStrokes

[![build](https://github.com/Tobys2026/KeyStrokes/actions/workflows/build.yml/badge.svg)](https://github.com/Tobys2026/KeyStrokes/actions/workflows/build.yml)
![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)
![Platform](https://img.shields.io/badge/platform-Windows-blue)
![License](https://img.shields.io/badge/license-MIT-green)

A native, local-first keystroke telemetry and productivity tracker for Windows 11 — built with **WPF on .NET 10** and a low-level Win32 keyboard hook. It counts *how much* and *how fast* you type (per-key frequencies, KPM, daily trends) without recording the text you type.

> **Privacy by design.** KeyStrokes stores per-key daily totals, never the order keys were pressed. It makes **zero network calls**, and it pauses when a listed app is focused or a window title looks like a sign-in page. See [Known limitations](#known-limitations) for what that cannot catch.

<!-- TODO: add screenshots, e.g. docs/dashboard.png and docs/heatmap.png -->
<!-- ![Dashboard](docs/dashboard.png) -->

---

## Features

| Module | What it does |
| --- | --- |
| **Overview** | Today, live speed, session and all-time figures, a keyboard and mouse heatmap, top keys and session details on one screen. |
| **Mouse metrics** | Click counts per button, scroll-wheel ticks and total distance travelled by the pointer and wheel. Only counts and distances are stored, never positions or paths. |
| **Master toggle** | A prominent switch. When off, the keyboard hook is **fully removed**, so nothing is captured. On a fresh install nothing is recorded until you press Start. |
| **Keys** | A searchable, sortable grid of every key with exact counts, category, and share of total (scope: all-time / today / session). |
| **Heatmap** | A virtual keyboard whose keys glow from cold blue → hot neon pink by usage, with a separate scale for the mouse. |
| **History** | Daily / weekly / monthly trend bars with totals, busiest period, daily average, and active-day count. |
| **System tray** | Closing the window minimizes to the tray; right-click to pause/resume or exit. |
| **Export** | CSV of the key breakdown (following the selected range and search) and JSON of the full data. |
| **Privacy exclusions** | Configurable list of protected apps and window-title keywords that suspend capture. |

## Design

- **Windows 11 feel:** custom window chrome, rounded corners, and a dark navy palette (`#0B0F19`) with electric-indigo → neon-pink accents.
- **Keyboard-first layout:** tabs along the top, with the heatmap as the centrepiece.
- **Motion:** flowing accent gradients (off when Windows animations are off), easing counters and a springing switch.

## Architecture

```
Interop/        Win32 P/Invoke + the dedicated-thread input monitor (WH_KEYBOARD_LL + WinEvent)
Services/       TrackingService (engine), StorageService (atomic JSON), PrivacyService,
                KeyMapper, ExportService
Models/         AppData (persistence) + observable UI models
ViewModels/     MVVM: MainViewModel shell + one PageViewModel per view
Controls/       AnimatedNumber (odometer), CardBorder
Views/          Overview (Dashboard + Heatmap) / Keys / History / Settings
Themes/         Palette.xaml + Styles.xaml (all control styling)
```

**Low input lag.** The low-level keyboard hook runs on its own background thread with a private Win32 message pump. Its callback does a small, fixed amount of work: it checks the focused window and updates counters under a short lock. The UI polls the values a few times a second, so typing is never blocked behind the WPF UI thread.

**Careful saving.** Persistence uses `System.Text.Json` (no external packages), writing to a temporary file, flushing it to disk and then swapping it in. A backup holding everything up to the previous day is used if the main file is damaged. Data auto-saves every 15 s and on exit.

## Requirements

- Windows 10 / 11
- [.NET 10 SDK](https://dotnet.microsoft.com/download) (the WindowsDesktop runtime)

No NuGet packages and no Windows App SDK workload are required.

## Build & run

```powershell
dotnet run --project src/KeyStrokes -c Release
```

or build an executable:

```powershell
dotnet build src/KeyStrokes -c Release
# -> src/KeyStrokes/bin/Release/net10.0-windows/KeyStrokes.exe
```

A self-contained single file:

```powershell
dotnet publish src/KeyStrokes -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true
```

## Where data lives

`%APPDATA%\KeyStrokes\data.json` (with `data.json.bak`). To reset all statistics use **Erase all data** in Settings, or delete both files.

## Known limitations

- Password fields in windows with ordinary titles are not detected, nor are sign-in titles in other languages or browser-extension password vaults.
- Per-key counts are kept for each day, so a day with very little typing can hint at which characters were used.
- Typing in apps running as administrator is not counted.
- Software-generated keys, including the on-screen keyboard and key remappers, are ignored unless you enable them in Settings.
- Windows only (Win32 low-level hooks).
- No automated tests yet.

## Packaging & signing (optional next step)

The project is structured for clean MSIX packaging. To distribute warning-free:

1. Add a **Windows Application Packaging Project** referencing `KeyStrokes.csproj`.
2. In `Package.appxmanifest`, declare **no capabilities** (KeyStrokes needs none — reinforcing the air-gapped guarantee).
3. Sign with `signtool` using a code-signing certificate.

Because the app is dual-use (it functions like a keylogger), signing and a no-network manifest are what let it deploy without SmartScreen/AV friction.

## License

[MIT](LICENSE)

## A note on responsible use

KeyStrokes is a **self-monitoring** tool: run it on your own machine to understand your own typing. It is intentionally transparent (visible UI + tray icon), consensual (a master switch that fully unhooks), local-only, and privacy-preserving (aggregate counts only, sensitive-field exclusions). Do not use it to monitor other people without their knowledge and consent.
