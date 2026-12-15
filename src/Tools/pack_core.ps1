param(
    [Parameter(Mandatory = $true)][string]$InputDll,
    [Parameter(Mandatory = $true)][string]$OutputFile
)

$ErrorActionPreference = "Stop"

if (-not (Test-Path -LiteralPath $InputDll)) {
    throw "Rust core not found: $InputDll"
}

$csharp = @'
using System;
using System.Collections.Generic;

public static class BetterRadioLz4Pack
{
    public static byte[] Compress(byte[] src)
    {
        int n = src.Length;
        var dst = new List<byte>(Math.Max(64, n / 2));
        int[] hash = new int[1 << 16];
        for (int j = 0; j < hash.Length; j++) hash[j] = -1;

        int anchor = 0;
        int i = 0;
        while (i + 12 < n)
        {
            uint v = BitConverter.ToUInt32(src, i);
            int h = (int)((v * 2654435761u) >> 16) & 0xFFFF;
            int refPos = hash[h];
            hash[h] = i;

            if (refPos >= 0 && i - refPos <= 65535 && BitConverter.ToUInt32(src, refPos) == v)
            {
                int len = 4;
                while (i + len < n - 5 && src[refPos + len] == src[i + len]) len++;

                int litLen = i - anchor;
                int matchLen = len - 4;
                int token = (Math.Min(litLen, 15) << 4) | Math.Min(matchLen, 15);
                dst.Add((byte)token);
                if (litLen >= 15)
                {
                    int r = litLen - 15;
                    while (r >= 255) { dst.Add(255); r -= 255; }
                    dst.Add((byte)r);
                }
                for (int k = 0; k < litLen; k++) dst.Add(src[anchor + k]);

                int off = i - refPos;
                dst.Add((byte)(off & 0xFF));
                dst.Add((byte)((off >> 8) & 0xFF));

                if (matchLen >= 15)
                {
                    int r = matchLen - 15;
                    while (r >= 255) { dst.Add(255); r -= 255; }
                    dst.Add((byte)r);
                }

                i += len;
                anchor = i;
            }
            else
            {
                i++;
            }
        }

        int lastLit = n - anchor;
        dst.Add((byte)(Math.Min(lastLit, 15) << 4));
        if (lastLit >= 15)
        {
            int r = lastLit - 15;
            while (r >= 255) { dst.Add(255); r -= 255; }
            dst.Add((byte)r);
        }
        for (int k = 0; k < lastLit; k++) dst.Add(src[anchor + k]);
        return dst.ToArray();
    }
}
'@

Add-Type -TypeDefinition $csharp -Language CSharp

$bytes = [System.IO.File]::ReadAllBytes($InputDll)
$compressed = [BetterRadioLz4Pack]::Compress($bytes)

# Формат: [4 байта исходного размера little-endian] + LZ4-блок + XOR
$payload = New-Object byte[] (4 + $compressed.Length)
$payload[0] = [byte]($bytes.Length -band 0xFF)
$payload[1] = [byte](($bytes.Length -shr 8) -band 0xFF)
$payload[2] = [byte](($bytes.Length -shr 16) -band 0xFF)
$payload[3] = [byte](($bytes.Length -shr 24) -band 0xFF)
[Array]::Copy($compressed, 0, $payload, 4, $compressed.Length)

$key = [System.Text.Encoding]::UTF8.GetBytes("BetterRadioCoreKey2026!Secure")
for ($i = 0; $i -lt $payload.Length; $i++) {
    $payload[$i] = $payload[$i] -bxor $key[$i % $key.Length]
}

$dir = Split-Path -Parent $OutputFile
if (-not (Test-Path -LiteralPath $dir)) {
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
}
[System.IO.File]::WriteAllBytes($OutputFile, $payload)

Write-Host ("[BetterRadio] Packed Rust core (LZ4): {0:N0} -> {1:N0} bytes" -f $bytes.Length, $payload.Length)
