# Bundled Npcap installer

Place the official Npcap installer here as:

```
npcap-installer.exe
```

## How to get it

```powershell
# From repo root — downloads free edition for local packaging
.\scripts\fetch-npcap.ps1
```

Or drop in **Npcap OEM** (`npcap-oem-*.exe` renamed to `npcap-installer.exe`) if you hold a redistribution license from [npcap.com/oem](https://npcap.com/oem/).

## License warning (important)

The **Npcap free edition does not allow external redistribution**.  
From [npcap.com](https://npcap.com/#download):

> The free version of Npcap may be used (**but not externally redistributed**) on up to 5 systems…

Shipping free Npcap inside a public WindTraffic installer/GitHub Release without an **Npcap OEM Redistribution License** violates those terms.

| Use case | What to do |
|----------|------------|
| Local builds / testing | `fetch-npcap.ps1` is fine |
| Public/commercial product | Buy [Npcap OEM Redistribution](https://npcap.com/oem/redist.html), place OEM installer here |
| No OEM yet | Installer/app can **download** Npcap at install/first-run (not redistributing) |

This directory’s `npcap-installer.exe` is **gitignored** so the free binary is not committed by accident.
