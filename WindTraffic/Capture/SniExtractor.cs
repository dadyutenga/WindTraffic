using System.Buffers.Binary;
using System.Text;

namespace WindTraffic.Capture;

/// <summary>
/// Extracts Server Name Indication (SNI) from TLS ClientHello packets
/// without decrypting the rest of the handshake.
/// </summary>
public static class SniExtractor
{
    private const byte ContentTypeHandshake = 0x16;
    private const byte HandshakeTypeClientHello = 0x01;
    private const ushort ExtensionServerName = 0x0000;
    private const byte NameTypeHostName = 0x00;

    /// <summary>
    /// Attempts to parse SNI from a TCP payload that may contain a TLS record.
    /// Returns null if not a ClientHello or SNI is absent/malformed.
    /// </summary>
    public static string? TryExtract(ReadOnlySpan<byte> payload)
    {
        try
        {
            if (payload.Length < 5)
                return null;

            // TLS record header: type(1) version(2) length(2)
            if (payload[0] != ContentTypeHandshake)
                return null;

            int recordLen = BinaryPrimitives.ReadUInt16BigEndian(payload.Slice(3, 2));
            if (recordLen < 4 || payload.Length < 5 + Math.Min(recordLen, 4))
                return null;

            var handshake = payload.Slice(5);
            if (handshake.Length < 4 || handshake[0] != HandshakeTypeClientHello)
                return null;

            // Handshake length is 3 bytes big-endian
            int hsLen = (handshake[1] << 16) | (handshake[2] << 8) | handshake[3];
            if (hsLen < 34 || handshake.Length < 4 + 34)
                return null;

            int offset = 4; // skip handshake header

            // client_version (2) + random (32)
            offset += 34;

            // session_id
            if (offset >= handshake.Length) return null;
            int sessionIdLen = handshake[offset];
            offset += 1 + sessionIdLen;

            // cipher_suites
            if (offset + 2 > handshake.Length) return null;
            int cipherLen = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(offset, 2));
            offset += 2 + cipherLen;

            // compression_methods
            if (offset + 1 > handshake.Length) return null;
            int compLen = handshake[offset];
            offset += 1 + compLen;

            // extensions
            if (offset + 2 > handshake.Length) return null;
            int extTotal = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(offset, 2));
            offset += 2;

            int extEnd = offset + extTotal;
            if (extEnd > handshake.Length)
                extEnd = handshake.Length;

            while (offset + 4 <= extEnd)
            {
                ushort extType = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(offset, 2));
                ushort extLen = BinaryPrimitives.ReadUInt16BigEndian(handshake.Slice(offset + 2, 2));
                offset += 4;

                if (offset + extLen > extEnd)
                    break;

                if (extType == ExtensionServerName)
                {
                    var sni = ParseServerNameList(handshake.Slice(offset, extLen));
                    if (!string.IsNullOrEmpty(sni))
                        return sni;
                }

                offset += extLen;
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ParseServerNameList(ReadOnlySpan<byte> data)
    {
        if (data.Length < 2)
            return null;

        int listLen = BinaryPrimitives.ReadUInt16BigEndian(data);
        int offset = 2;
        int listEnd = 2 + listLen;
        if (listEnd > data.Length)
            listEnd = data.Length;

        while (offset + 3 <= listEnd)
        {
            byte nameType = data[offset];
            ushort nameLen = BinaryPrimitives.ReadUInt16BigEndian(data.Slice(offset + 1, 2));
            offset += 3;

            if (offset + nameLen > listEnd)
                break;

            if (nameType == NameTypeHostName && nameLen > 0)
            {
                var host = Encoding.ASCII.GetString(data.Slice(offset, nameLen));
                // Basic sanity: printable hostname chars
                if (host.Length > 0 && host.All(c => c is >= (char)0x21 and <= (char)0x7E))
                    return host.ToLowerInvariant();
            }

            offset += nameLen;
        }

        return null;
    }
}
