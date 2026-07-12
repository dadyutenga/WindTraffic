# WindTraffic — Project Specification

**Brand:** BIG LITE CODE
**Author:** Dady Utenga
**Type:** Standalone Windows desktop application (shippable product, not internal-only)
**Stack:** .NET 10, WPF (UI) + WinForms interop (system tray), SharpPcap/PacketDotNet (capture)

---

## 1. Product Summary

WindTraffic is a native Windows network monitoring app that shows:
- **Real-time traffic** (live speed, top consumers) via a system tray icon
- **Domain-level usage** — which websites/services are consuming the most data
- **Process-level usage** — which running apps are consuming the most data
- **Historical usage** — daily/weekly/monthly breakdowns, not just live snapshot

It is intended to eventually ship as a standalone product under BIG LITE CODE (dadyprojects.tech), similar in spirit to GlassWire/NetLimiter but leaner and tailored to the author's needs.

---

## 2. Core Requirements

### 2.1 Real-Time Monitoring
- System tray icon always visible, showing live upload/download speed
- Tray tooltip or flyout shows current top domain and top process
- Main window shows a live-updating dashboard (refresh interval: 1 second)
- App must survive minimizing to tray (closing the window hides it, doesn't exit the process)

### 2.2 Domain-Level Attribution
- Capture traffic at the packet level (raw sockets via Npcap driver)
- Extract SNI (Server Name Indication) from TLS ClientHello packets to identify the destination domain without decrypting traffic
- Cache domain-per-connection (5-tuple: src IP, src port, dst IP, dst port, protocol) since SNI only appears once per TLS handshake
- Fallback to raw IP address (with optional reverse DNS lookup) when SNI isn't available (e.g. plain HTTP, non-TLS traffic, or UDP/QUIC)
- Aggregate bytes per domain over configurable time windows (live / today / this week / this month / all-time)

### 2.3 Process-Level Attribution
- Use Windows IP Helper API (`GetExtendedTcpTable`, `GetExtendedUdpTable`) to map local port → owning process ID → process name
- Correlate captured packets (by local port) to the owning process in near real-time
- Handle process churn gracefully (short-lived processes that exit before lookup — attribute to "Unknown" rather than crashing)
- Aggregate bytes per process over the same time windows as domain-level data

### 2.4 Historical Data & Persistence
- Local persistent storage (SQLite recommended — file-based, no external dependency, ships with the app)
- Schema should support:
  - Raw/aggregated traffic samples with timestamp, domain, process, bytes up, bytes down
  - Efficient rollups (hourly → daily → weekly) to avoid unbounded row growth over long-term use
- Historical views in the UI:
  - "Today" summary (default view)
  - Date range picker for custom periods
  - Top N domains and top N processes for the selected period, sortable by usage
  - Simple usage-over-time chart (line or bar) for the selected period
- Data retention policy should be configurable (e.g. keep raw samples 30 days, rollups indefinitely)

### 2.5 Direction Detection (Upload vs Download)
- Distinguish outbound (upload) vs inbound (download) bytes per packet based on whether the local machine is source or destination
- Surface both directions separately in UI (not just combined total)

---

## 3. Non-Functional Requirements

- **Elevation:** App must run as Administrator (required for raw packet capture). Use an application manifest with `requireAdministrator`.
- **Dependency handling:** Npcap must be installed on the target machine for capture to work. Since this is a shippable product:
  - Detect at startup whether Npcap is present
  - If missing, show a clear setup dialog with a direct link/instructions, rather than crashing or silently failing
  - Consider bundling the Npcap installer with the WindTraffic installer (Npcap license permits redistribution under certain conditions — verify licensing terms before shipping)
- **Performance:** Capture loop must not block the UI thread; all packet processing happens on background thread(s), with snapshots marshaled to the UI thread on a timer (1s tick)
- **Resilience:** Malformed or partial packets must never crash the capture loop — parse defensively and skip on any exception
- **Resource usage:** Process-to-port mapping (`GetExtendedTcpTable`) is relatively expensive if called per-packet at high traffic volumes — consider caching the port map and refreshing it every N ms rather than on every single packet

---

## 4. Architecture Overview

```
WindTraffic/
├── App.xaml(.cs)              # Entry point, wires capture engine + tray + main window
├── MainWindow.xaml(.cs)        # Live dashboard + historical views
├── app.manifest                # requireAdministrator
├── TrayIconManager.cs           # NotifyIcon, live tooltip, context menu
├── Capture/
│   ├── NetworkCaptureService.cs   # SharpPcap capture loop, aggregation, snapshot events
│   ├── SniExtractor.cs            # TLS ClientHello parser → domain name
│   └── ProcessNetworkMapper.cs    # IP Helper API → port-to-process mapping
├── Storage/
│   ├── TrafficDbContext.cs        # SQLite schema + access layer
│   ├── RollupService.cs           # Hourly/daily/weekly aggregation jobs
│   └── RetentionPolicy.cs         # Cleanup of old raw samples
├── Models/
│   ├── TrafficSnapshot.cs         # Live in-memory snapshot (already scaffolded)
│   ├── DomainUsageRecord.cs       # Persisted per-domain usage row
│   └── ProcessUsageRecord.cs      # Persisted per-process usage row
└── Setup/
    └── NpcapSetupDialog.xaml(.cs) # First-run dependency check + guidance
```

**Data flow:**
1. `NetworkCaptureService` captures packets → extracts SNI + maps to process → updates in-memory `ConcurrentDictionary` counters
2. Every 1s tick: emits a `TrafficSnapshot` event (live view) AND writes an incremental record to SQLite (historical view)
3. Background `RollupService` periodically compacts raw samples into hourly/daily rollups
4. UI subscribes to live snapshots for the dashboard, and queries SQLite directly for historical views

---

## 5. Already-Scaffolded Code (Reference)

The following files have already been drafted in a prior session and can be used as a starting point — they implement the real-time capture/tray/UI pipeline described above, but **do not yet include the Storage/historical layer** (Section 2.4/4 above), which is the next major piece of work:

- `WindTraffic.csproj` — net10.0-windows, WPF + WinForms interop, SharpPcap/PacketDotNet packages
- `app.manifest` — requireAdministrator
- `Capture/SniExtractor.cs` — TLS ClientHello SNI parsing
- `Capture/ProcessNetworkMapper.cs` — port-to-process mapping via IP Helper API
- `Capture/NetworkCaptureService.cs` — capture loop + in-memory aggregation + snapshot events
- `TrayIconManager.cs` — NotifyIcon with live tooltip
- `MainWindow.xaml` / `MainWindow.xaml.cs` — live dashboard UI
- `App.xaml` / `App.xaml.cs` — wiring/entry point

**Known gaps in the current scaffold that need addressing:**
- Direction detection (up vs down) is currently a simplification — all bytes are counted as "download". Needs real logic based on local vs remote address/port comparison.
- Process mapping (`GetPortToProcessMap`) is called per-packet in the current draft — needs caching/throttling for performance at scale.
- No SQLite/historical layer exists yet — purely in-memory, resets on app restart.
- No Npcap presence detection/setup dialog yet — currently just shows a MessageBox if zero devices are found.
- No network interface picker UI — currently auto-selects the first available device.
- IPv6 is not yet handled in `ProcessNetworkMapper` (IPv4-only via `AF_INET`).

---

## 6. Suggested Build Order (for an agent picking this up)

1. **Fix direction detection** in `NetworkCaptureService` (up vs down bytes)
2. **Throttle process mapping** — cache port→process map, refresh every 500ms–1s instead of per-packet
3. **Add SQLite storage layer** — schema, write path from live snapshots, basic read queries
4. **Build historical UI views** — date range picker, top-N tables, simple chart
5. **Add rollup/retention background job**
6. **Add Npcap detection + setup dialog** for first-run experience
7. **Add network interface picker** (currently hardcoded to first device)
8. **IPv6 support** in process mapping
9. **Packaging/installer** — bundle or prompt for Npcap, code signing considerations for distribution

---

## 7. Open Questions for Product Decisions

- Retention window for raw samples before rollup (suggested default: 30 days)?
- Should historical charts be per-domain, per-process, or a combined timeline with a filter toggle?
- Is a data cap / alert feature (e.g. GlassWire-style "notify at X GB") in scope for v1, or deferred to v2?
- Distribution format: MSIX, traditional installer (Inno Setup/WiX), or portable exe?
