# Changelog

All notable changes to WindTraffic (BIG LITE CODE) are documented in this file.

## [1.0.1] — 2026-07-13

### Added
- **Npcap bundling support**: ships `Dependencies\npcap-installer.exe` when present at publish time
- First-run dialog: **Install bundled Npcap**, **Download & install** (from npcap.com), Retry
- `scripts/fetch-npcap.ps1` — pulls free installer for local packaging
- Inno Setup optional task to run bundled Npcap when the driver is missing

### Notes
- Free Npcap **must not** be externally redistributed without an [Npcap OEM Redistribution License](https://npcap.com/oem/redist.html). Place the OEM installer at `third_party/npcap/npcap-installer.exe` for legal public/commercial products. Runtime download does not redistribute the binary.

## [1.0.0] — 2026-07-12

### Added
- Live packet capture with domain (SNI / HTTP Host) and process attribution
- Dashboard: live rates, top domains/processes, session totals, rolling speed chart
- History view with period filters and SQLite-backed persistence
- System tray icon with live speeds
- First-run Npcap detection dialog
- **Speed Test** view: download / upload / ping / jitter with local history and trend chart
- Self-contained installer packaging (Inno Setup) and publish script

### Performance
- Process→port map refreshed on a timer (not per packet)
- Capture callback only enqueues raw frames; parsing runs on a bounded consumer queue
- SQLite sample writes buffered and flushed in batches
- Capture start and device enumeration deferred off the UI thread
- Usage lists update in place to reduce DataGrid visual-tree churn

### Requirements
- Windows 10 21H2+ / Windows 11 (x64)
- Administrator elevation (manifest)
- [Npcap](https://npcap.com/#download) (bundled when packaging allows, or download on first run)
