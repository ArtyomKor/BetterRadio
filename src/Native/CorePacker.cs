using System;
using System.IO;

namespace BetterRadio
{
    /// <summary>
    /// Pure managed decoder for the packed native core format produced by
    /// <c>Tools\pack_core.ps1</c>: <c>[4-byte size LE][LZ4 block]</c> (already XOR-decrypted).
    /// Unity 5 Mono lacks working GZipStream/DeflateStream, so LZ4 is decoded manually.
    /// </summary>
    internal static class CorePacker
    {
        /// <summary>Unpacks payload = little-endian uncompressed size + LZ4 block.</summary>
        internal static byte[] Decompress(byte[] payload)
        {
            if (payload == null || payload.Length < 5)
                throw new InvalidOperationException(Localization.Get("core_invalid_payload"));

            int outputSize = payload[0] | (payload[1] << 8) | (payload[2] << 16) | (payload[3] << 24);
            if (outputSize <= 0)
                throw new InvalidOperationException(Localization.Format("core_invalid_size", outputSize));

            byte[] output = new byte[outputSize];
            int ip = 4;
            int end = payload.Length;
            int op = 0;

            while (ip < end)
            {
                int token = payload[ip++];
                int litLen = token >> 4;
                if (litLen == 15)
                {
                    int b;
                    do { b = payload[ip++]; litLen += b; } while (b == 255);
                }

                if (litLen > 0)
                {
                    if (ip + litLen > end || op + litLen > outputSize)
                        throw new InvalidOperationException(Localization.Get("core_lz4_literals"));
                    Buffer.BlockCopy(payload, ip, output, op, litLen);
                    ip += litLen;
                    op += litLen;
                }

                if (ip >= end) break;

                if (ip + 2 > end) throw new InvalidOperationException(Localization.Get("core_lz4_offset"));
                int offset = payload[ip] | (payload[ip + 1] << 8);
                ip += 2;
                if (offset <= 0 || offset > op) throw new InvalidOperationException(Localization.Get("core_lz4_offset_value"));

                int matchLen = token & 0x0F;
                if (matchLen == 15)
                {
                    int b;
                    do { b = payload[ip++]; matchLen += b; } while (b == 255);
                }
                matchLen += 4;

                if (op + matchLen > outputSize)
                    throw new InvalidOperationException(Localization.Get("core_lz4_match_overflow"));

                int srcPos = op - offset;
                for (int k = 0; k < matchLen; k++)
                    output[op + k] = output[srcPos + k];
                op += matchLen;
            }

            if (op != outputSize)
                throw new InvalidOperationException(Localization.Format("core_lz4_size_mismatch", op, outputSize));

            return output;
        }

        /// <summary>FNV-1a 32-bit hash used only for temporary file naming.</summary>
        internal static string ComputeHash(byte[] data)
        {
            uint hash = 2166136261u;
            for (int i = 0; i < data.Length; i++)
            {
                hash ^= data[i];
                hash *= 16777619u;
            }
            return hash.ToString("x8");
        }
    }
}
