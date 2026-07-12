# Changelog

All notable changes to WindTraffic (BIG LITE CODE) are documented in this file.

## [1.0.0] — 2026-07-12

### Added
- Live packet capture with domain (SNI / HTTP Host) and process attribution
- Dashboard: live rates, top domains/processes, session totals, rolling speed chart
- History view with period filters and SQLite-backed persistence
- System tray icon with live speeds
- First-run Npcap detection dialog (Option B: prompt, do not bundle)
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
- [Npcap](https://npcap.com/#download) installed separately
