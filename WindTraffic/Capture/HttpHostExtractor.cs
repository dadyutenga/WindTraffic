using System.Text;

namespace WindTraffic.Capture;

/// <summary>
/// Extracts the Host header from plain HTTP request payloads (non-TLS).
/// </summary>
public static class HttpHostExtractor
{
    /// <summary>
    /// Returns hostname from an HTTP request line + headers payload, or null.
    /// Only looks at request-like payloads (GET/POST/…) with a Host: header.
    /// </summary>
    public static string? TryExtract(ReadOnlySpan<byte> payload)
    {
        try
        {
            if (payload.Length < 16)
                return null;

            // Fast reject: TLS handshake, binary noise
            byte b0 = payload[0];
            if (b0 is 0x16 or 0x14 or 0x15 or 0x17) // TLS record types
                return null;
            if (b0 < 0x41 || b0 > 0x5A) // must start with A-Z (HTTP method)
            {
                // Allow lowercase methods rarely used
                if (b0 < 0x61 || b0 > 0x7A)
                    return null;
            }

            // Limit scan window — Host is almost always in the first ~2KB
            int len = Math.Min(payload.Length, 2048);
            // Need printable ASCII start
            if (!LooksLikeHttpRequest(payload.Slice(0, Math.Min(16, len))))
                return null;

            // Scan for "\nHost:" or "\r\nHost:" case-insensitive
            for (int i = 0; i < len - 6; i++)
            {
                // Line start after CR/LF or at start
                bool lineStart = i == 0
                    || payload[i - 1] == (byte)'\n'
                    || payload[i - 1] == (byte)'\r';
                if (!lineStart) continue;

                if (!MatchHostHeader(payload, i, len, out int valueStart))
                    continue;

                // Value until CR/LF
                int end = valueStart;
                while (end < len)
                {
                    byte c = payload[end];
                    if (c is (byte)'\r' or (byte)'\n')
                        break;
                    end++;
                }

                if (end <= valueStart)
                    continue;

                // Trim spaces
                while (valueStart < end && payload[valueStart] is (byte)' ' or (byte)'\t')
                    valueStart++;
                while (end > valueStart && payload[end - 1] is (byte)' ' or (byte)'\t')
                    end--;

                if (end <= valueStart)
                    continue;

                var host = Encoding.ASCII.GetString(payload.Slice(valueStart, end - valueStart));
                host = NormalizeHost(host);
                if (host != null)
                    return host;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static bool LooksLikeHttpRequest(ReadOnlySpan<byte> head)
    {
        // Common methods
        return StartsWith(head, "GET ")
            || StartsWith(head, "POST ")
            || StartsWith(head, "HEAD ")
            || StartsWith(head, "PUT ")
            || StartsWith(head, "DELETE ")
            || StartsWith(head, "OPTIONS ")
            || StartsWith(head, "PATCH ")
            || StartsWith(head, "CONNECT ")
            || StartsWith(head, "get ")
            || StartsWith(head, "post ");
    }

    private static bool StartsWith(ReadOnlySpan<byte> data, string s)
    {
        if (data.Length < s.Length) return false;
        for (int i = 0; i < s.Length; i++)
        {
            if (data[i] != (byte)s[i]) return false;
        }
        return true;
    }

    private static bool MatchHostHeader(ReadOnlySpan<byte> payload, int i, int len, out int valueStart)
    {
        valueStart = 0;
        // "Host:" case-insensitive (4 letters + colon)
        if (i + 5 > len) return false;
        if (!EqFold(payload[i], 'H')) return false;
        if (!EqFold(payload[i + 1], 'o')) return false;
        if (!EqFold(payload[i + 2], 's')) return false;
        if (!EqFold(payload[i + 3], 't')) return false;
        if (payload[i + 4] != (byte)':') return false;
        valueStart = i + 5;
        return true;
    }

    private static bool EqFold(byte b, char c)
    {
        if (b == (byte)c) return true;
        // case fold A-Z / a-z
        if (c is >= 'A' and <= 'Z')
            return b == (byte)(c + 32);
        if (c is >= 'a' and <= 'z')
            return b == (byte)(c - 32);
        return false;
    }

    private static string? NormalizeHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
            return null;

        host = host.Trim().ToLowerInvariant();

        // Strip port: example.com:8080  or  [2001:db8::1]:443
        if (host.StartsWith('['))
        {
            int close = host.IndexOf(']');
            if (close > 1)
                host = host[1..close];
        }
        else
        {
            int colon = host.LastIndexOf(':');
            // Only strip if it looks like host:port (not IPv6 without brackets)
            if (colon > 0 && host.IndexOf(':') == colon)
                host = host[..colon];
        }

        if (host.Length == 0 || host.Length > 253)
            return null;

        // Basic hostname sanity
        foreach (char c in host)
        {
            if (c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '-' or ':')
                continue;
            // allow hex-ish IPv6 chars already covered; reject others
            if (c is >= 'A' and <= 'F') continue;
            return null;
        }

        return host;
    }
}
