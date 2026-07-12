# WindTraffic UI — Implementation Plan (Part by Part)

Based on the dashboard mockup. We build this incrementally — one part at a time, review, then move to the next.

**Status legend:** ✅ done · 🔲 not started

---

## Part 0 — Theme Foundation
✅ `Theme.xaml` — dark navy palette, card/border brushes, accent colors (green/orange/blue), mono font, nav button styles, stat-card/panel styles
✅ Registered in `App.xaml` as merged resource dictionary

---

## Part 1 — Shell Layout
🔲 Top-level `Grid`: 3 columns — fixed sidebar (~260px) | content area (`*`)
🔲 Window chrome: remove default WPF titlebar look if we want a custom one later (defer — keep native titlebar for now, focus on content)
🔲 Overall background = `BgBrush`

---

## Part 2 — Sidebar
🔲 Logo block: icon tile + "WindTraffic" title + "NETWORK MONITOR" subtitle (small, muted, letter-spaced)
🔲 Nav list: Overview (active/green), History, Processes, Domains — icons + label, using `NavItemStyle` / `NavItemActiveStyle`
🔲 Bottom-of-sidebar block: "Export Data" button (accent blue/teal), Support link, Network Admin account row with avatar circle + "Monitoring Active" subtitle
🔲 Click handling: switching nav items swaps the active style and (later) swaps the content view

---

## Part 3 — Top Bar
🔲 Left: live status dot (green, pulsing later) + "Live Status: Active" text
🔲 Center-left nav tabs: Dashboard (active/underlined), Metrics, Logs, Settings — plain text tabs, not sidebar buttons
🔲 Right: network interface dropdown (bound to `NetworkCaptureService.GetAvailableDevices()`), bell icon, settings gear icon

---

## Part 4 — Stat Cards Row
🔲 4 cards in a `UniformGrid` or `Grid` with `ColumnDefinitions="*,*,*,*"` and spacing
🔲 Card 1: "CURRENT DOWNLOAD" — big green number + unit (KB/s) + down-arrow icon + thin progress/underline bar
🔲 Card 2: "CURRENT UPLOAD" — same pattern, orange, up-arrow icon
🔲 Card 3: "SESSION DOWN" — big white number + unit + small green trend caption ("Stable connection")
🔲 Card 4: "SESSION UP" — big white number + unit + small orange caption ("Heavy traffic recorded")
🔲 All values bound live from `TrafficSnapshot` (1s tick) — needs session-total tracking added to `NetworkCaptureService` (currently only has running totals, not per-session reset)

---

## Part 5 — Top Domains Panel
🔲 Header row: globe icon + "Top Domains" title + "View All" button (top-right)
🔲 Table header: Domain | Down | Up | Total
🔲 Rows bound to `TrafficSnapshot.TopSites`, each showing formatted Down/Up/Total (need to split by direction — current scaffold only tracks combined bytes per domain, must extend `SiteUsage` model to carry `BytesUp`/`BytesDown` separately)
🔲 Alternating row background (`RowAltBrush`)
🔲 Pagination dots at bottom (3 dots shown in mockup) — simple page indicator, no functional paging needed for v1 unless requested

---

## Part 6 — Top Processes Panel
🔲 Header row: chip icon + "Top Processes" title + filter icon + overflow (⋮) icon top-right
🔲 Table header: Process | Down | Up | Total
🔲 Rows bound to `TrafficSnapshot.TopProcesses`, same up/down split as Part 5, plus a small colored status dot per row (color currently seems cosmetic/random per process in the mockup — we can map it to a stable hash-based color per process name)
🔲 Footer: "Showing 6 of 42 processes" + prev/next pager buttons — needs real pagination logic since process list can be long (unlike top domains which is usually capped at ~10)

---

## Part 7 — Traffic Latency Chart
🔲 Header: title "Traffic Latency" + "Last 60 seconds" subtitle + legend (Inbound = green, Outbound = orange)
🔲 Chart body: smoothed area/line chart, dual series (inbound/outbound), rolling 60-second window
🔲 Implementation choice needed: hand-rolled `Path` with Bezier segments on a `Canvas` (no extra dependency) vs. lightweight charting lib (e.g. `LiveCharts2`, adds a NuGet dependency)
🔲 Data source: needs a rolling buffer of per-second speed samples (currently `NetworkCaptureService` only exposes the latest tick, not history of the last 60 samples) — requires a small circular buffer added to the service

---

## Part 8 — Data Model Extensions Required
These are backend changes needed to support the UI above (not yet in the current scaffold):
🔲 `SiteUsage` / `ProcessUsage` — split `Bytes` into `BytesUp` + `BytesDown`
🔲 Session tracking — separate "since app start" totals from lifetime/historical totals (for Session Down/Up cards)
🔲 Rolling 60-sample speed buffer (per second, up + down separately) for the latency chart
🔲 Process list pagination support (page index, page size, total count) exposed from wherever the snapshot is queried

---

## Part 9 — Other Nav Destinations (Stubs for Now)
🔲 History — placeholder view for now; real implementation depends on the SQLite storage layer from the main spec doc (`WindTraffic_Spec.md`, Section 2.4)
🔲 Processes (full list) — dedicated view, likely same table as Part 6 but unpaged/full-height
🔲 Domains (full list) — same idea as above for Part 5
🔲 Metrics / Logs / Settings (top bar tabs) — placeholders, scope TBD

---

## Suggested Build Order From Here

1. Part 1 (Shell Layout) + Part 2 (Sidebar) — get the frame right first
2. Part 3 (Top Bar)
3. Part 4 (Stat Cards) — static XAML first, wire live data after
4. Part 5 + Part 6 (tables) — static XAML first, wire live data after
5. Part 8 (data model extensions) — needed before tables/cards can show real up/down/session numbers
6. Part 7 (chart) — most complex piece, save for last
7. Part 9 (stub nav destinations)

**Tell me which part number to start on and I'll write only that part's code.**
