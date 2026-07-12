using System.Diagnostics;
using System.IO;
using System.Net.Http;
using WindTraffic.Services;

namespace WindTraffic.Setup;

/// <summary>
/// Locates a bundled Npcap installer, or downloads the official free installer,
/// and launches it (interactive — free edition has no silent install).
/// </summary>
public static class NpcapInstaller
{
    /// <summary>Official free edition (update when bumping dependency).</summary>
    public const string DefaultDownloadUrl = "https://npcap.com/dist/npcap-1.88.exe";
    public const string BundledFileName = "npcap-installer.exe";

    /// <summary>
    /// Search order: app dir, Dependencies\, third_party\npcap\ (dev), parent dirs.
    /// </summary>
    public static string? FindBundledInstaller()
    {
        var bases = new List<string>();

        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
                bases.Add(Path.GetDirectoryName(exe)!);
        }
        catch { /* ignore */ }

        try
        {
            bases.Add(AppContext.BaseDirectory);
        }
        catch { /* ignore */ }

        // Walk up a few levels (dev: bin/Debug/netX → repo root)
        foreach (var b in bases.ToList())
        {
            var dir = b;
            for (int i = 0; i < 6 && !string.IsNullOrEmpty(dir); i++)
            {
                bases.Add(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }

        foreach (var root in bases.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(root)) continue;

            string[] candidates =
            [
                Path.Combine(root, BundledFileName),
                Path.Combine(root, "Dependencies", BundledFileName),
                Path.Combine(root, "npcap", BundledFileName),
                Path.Combine(root, "third_party", "npcap", BundledFileName),
            ];

            foreach (var c in candidates)
            {
                if (File.Exists(c))
                    return c;
            }

            // Any npcap-*.exe in Dependencies
            try
            {
                var dep = Path.Combine(root, "Dependencies");
                if (Directory.Exists(dep))
                {
                    var hit = Directory.EnumerateFiles(dep, "npcap*.exe")
                        .OrderByDescending(f => f)
                        .FirstOrDefault();
                    if (hit != null) return hit;
                }
            }
            catch { /* ignore */ }
        }

        return null;
    }

    public static bool IsBundledAvailable() => FindBundledInstaller() != null;

    /// <summary>Launch bundled installer if present. Returns false if not found or launch failed.</summary>
    public static bool TryRunBundled(out string? path, out string? error)
    {
        path = FindBundledInstaller();
        error = null;
        if (path == null)
        {
            error = "No bundled Npcap installer found.";
            return false;
        }
        return RunInstaller(path, out error);
    }

    /// <summary>
    /// Download official free Npcap to a temp file and run it.
    /// Does not redistribute — fetches at runtime from npcap.com.
    /// </summary>
    public static async Task<(bool Ok, string? Path, string? Error)> DownloadAndRunAsync(
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        try
        {
            progress?.Report("Downloading Npcap from npcap.com…");
            var temp = Path.Combine(Path.GetTempPath(), "npcap-installer-windtraffic.exe");

            using var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("WindTraffic/1.0 (BIG LITE CODE)");

            using var resp = await client.GetAsync(DefaultDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct)
                .ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            await using (var fs = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await resp.Content.CopyToAsync(fs, ct).ConfigureAwait(false);
            }

            progress?.Report("Starting Npcap installer…");
            if (!RunInstaller(temp, out var error))
                return (false, temp, error);

            return (true, temp, null);
        }
        catch (Exception ex)
        {
            return (false, null, ex.Message);
        }
    }

    public static bool RunInstaller(string installerPath, out string? error)
    {
        error = null;
        try
        {
            if (!File.Exists(installerPath))
            {
                error = "Installer file not found.";
                return false;
            }

            AppLog.Info($"Launching Npcap installer: {installerPath}");

            // Free edition: interactive UI only (no silent flags).
            // OEM silent install would use e.g. /S — only if you hold OEM rights.
            var psi = new ProcessStartInfo
            {
                FileName = installerPath,
                UseShellExecute = true,
                Verb = "runas", // Npcap needs elevation
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                error = "Could not start Npcap installer process.";
                return false;
            }

            proc.WaitForExit();
            AppLog.Info($"Npcap installer exited with code {proc.ExitCode}");
            // Exit code 0 usually success; non-zero may still mean user cancelled
            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            AppLog.Error($"Npcap installer failed: {ex.Message}");
            return false;
        }
    }
}
