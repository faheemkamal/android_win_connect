using System.Buffers.Binary;
using System.Security.Cryptography;

namespace PhoneBridge.Core.Security;

/// <summary>Commitment and 6-digit code from docs/PROTOCOL.md §4 (Pairing).</summary>
public static class PairingMath
{
    private static readonly byte[] CommitLabel = "PhoneBridge pairing commit v1"u8.ToArray();
    private static readonly byte[] CodeLabel = "PhoneBridge pairing code v1"u8.ToArray();

    public const int NonceSize = 32;

    public static byte[] NewNonce() => RandomNumberGenerator.GetBytes(NonceSize);

    public static byte[] Commitment(byte[] fpPhone, byte[] fpPc, byte[] nonceA) =>
        SHA256.HashData(Concat(CommitLabel, fpPhone, fpPc, nonceA));

    public static string Code(byte[] fpPhone, byte[] fpPc, byte[] nonceA, byte[] nonceB)
    {
        var digest = SHA256.HashData(Concat(CodeLabel, fpPhone, fpPc, nonceA, nonceB));
        uint value = BinaryPrimitives.ReadUInt32BigEndian(digest);
        return (value % 1_000_000).ToString("D6");
    }

    /// <summary>"137293" → "137 293".</summary>
    public static string FormatCode(string code) => code.Length == 6 ? $"{code[..3]} {code[3..]}" : code;

    private static byte[] Concat(params byte[][] parts)
    {
        var result = new byte[parts.Sum(p => p.Length)];
        int offset = 0;
        foreach (var part in parts)
        {
            part.CopyTo(result, offset);
            offset += part.Length;
        }
        return result;
    }
}
