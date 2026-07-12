# WindTraffic release checklist

Copy-paste before each release:

```
[ ] Version number bumped in WindTraffic.csproj (and scripts/publish.ps1 / installer/WindTraffic.iss #define)
[ ] CHANGELOG.md updated for this version
[ ] Tested on a clean Windows VM without .NET or Npcap pre-installed (validates self-contained publish + first-run Npcap prompt)
[ ] Tested "Run as Administrator" elevation prompt appears correctly
[ ] Tested speed test feature end-to-end (start, cancel mid-test, completed result saved correctly)
[ ] Confirmed no memory leak / runaway CPU after 30+ min of active capture
[ ] Installer built and smoke-tested on the clean VM (install → launch → uninstall)
[ ] SHA-256 checksum generated for the installer exe
[ ] GitHub Release drafted with notes, checksum, and Npcap requirement called out
[ ] Tag pushed (git tag vX.Y.Z && git push --tags), Release published (not left as draft)
```

## Build commands

```powershell
# Publish single-file self-contained binary
.\scripts\publish.ps1 -Version 1.0.0

# Also compile Inno Setup installer (requires Inno Setup 6)
.\scripts\publish.ps1 -Version 1.0.0 -Installer
```

## GitHub Release notes template

```markdown
## WindTraffic v1.0.0

Native Windows network monitor — domain & process traffic, history, and internet speed tests.

### Requirements
- **Windows 10 21H2+ / Windows 11** (x64)
- **Npcap** (required for packet capture): bundled when OEM/local packaging allows, else download on first run — https://npcap.com/#download
- Administrator rights (requested automatically)

**Npcap license:** Free edition cannot be externally redistributed. For public/commercial products use [Npcap OEM Redistribution](https://npcap.com/oem/redist.html). Place OEM installer at `third_party/npcap/npcap-installer.exe` before `publish.ps1 -Installer`.

### What's new
- See CHANGELOG.md

### Integrity
SHA-256: `<paste from dist\WindTraffic-Setup-v1.0.0.sha256.txt>`
```
