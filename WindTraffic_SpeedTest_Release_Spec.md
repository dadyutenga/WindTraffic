# WindTraffic — Speed Test, Performance & Release Packaging Spec

**Brand:** BIG LITE CODE  
**Companion docs:** `WindTraffic_Spec.md` (core architecture), `WindTraffic_UI_Plan.md` (dashboard UI)  
**Scope of this doc:** (1) Speed test feature + result persistence, (2) App-wide performance/smoothness pass, (3) Installer + release process

See the implementation under `WindTraffic/`, `installer/`, and `scripts/`. Priority order was: performance → speed test → installer/release.

Full original requirements are reflected in code; this file is the working companion index.

## Status (v1.0.0)

| Area | Status |
|------|--------|
| Throttled process mapping | Done (timer 500–750 ms) |
| Bounded packet queue + consumer | Done (`Channel`, drop-newest under overload) |
| Batched SQLite writes | Done (`SampleWriteBuffer`) |
| Async capture startup | Done (`App.OnStartup` background start) |
| In-place UI list updates | Done (`UsageRow` + `INotifyPropertyChanged`) |
| Speed Test nav + meters + history | Done (Cloudflare HTTP endpoints) |
| SQLite `speed_test_results` | Done |
| Inno Setup + publish script | Done (Option B Npcap notice) |
| Code signing | Deferred (SmartScreen note in checklist) |
