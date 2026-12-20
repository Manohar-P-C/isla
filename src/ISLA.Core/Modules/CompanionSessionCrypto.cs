using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;

namespace ISLA.Core.Modules;

/// <summary>
/// RFC 7748 X25519 key agreement, HKDF-SHA256 key derivation, and AES-256-GCM session framing
/// providing authenticated forward-secret encryption and monotonic replay protection for ISLA Phone Deck.
/// </summary>
public static class CompanionSessionCrypto
{
    public const int KeyByteLength = 32;
    public const int NonceByteLength = 12;
    public const int TagByteLength = 16;

    private static readonly BigInteger Curve25519Prime = (BigInteger.One << 255) - 19;
    private static readonly BigInteger Curve25519A24 = 121665;
    private static readonly byte[] BasePointU = BuildBasePoint();

    public static byte[] GenerateRandomBytes(int length)
    {
        byte[] bytes = new byte[length];
        RandomNumberGenerator.Fill(bytes);
        return bytes;
    }

    public static (byte[] PrivateKey, byte[] PublicKey) GenerateX25519KeyPair()
    {
        byte[] privateKey = GenerateRandomBytes(KeyByteLength);
        ClampX25519Scalar(privateKey);
        byte[] publicKey = ComputeX25519PublicKey(privateKey);
        return (privateKey, publicKey);
    }

    public static byte[] ComputeX25519PublicKey(ReadOnlySpan<byte> privateKey) =>
        ComputeX25519SharedSecret(privateKey, BasePointU);

    public static byte[] ComputeX25519SharedSecret(ReadOnlySpan<byte> privateKey, ReadOnlySpan<byte> peerPublicKey)
    {
        if (privateKey.Length != KeyByteLength)
        {
            throw new ArgumentException("X25519 private key must be 32 bytes.", nameof(privateKey));
        }

        if (peerPublicKey.Length != KeyByteLength)
        {
            throw new ArgumentException("X25519 public key must be 32 bytes.", nameof(peerPublicKey));
        }

        byte[] clampedScalar = privateKey.ToArray();
        ClampX25519Scalar(clampedScalar);

        byte[] uMasked = peerPublicKey.ToArray();
        uMasked[31] &= 0x7F;

        BigInteger k = DecodeLittleEndian(clampedScalar);
        BigInteger u = DecodeLittleEndian(uMasked);

        BigInteger x1 = u;
        BigInteger x2 = BigInteger.One;
        BigInteger z2 = BigInteger.Zero;
        BigInteger x3 = u;
        BigInteger z3 = BigInteger.One;
        int swap = 0;

        for (int t = 254; t >= 0; t--)
        {
            int kt = (int)((k >> t) & BigInteger.One);
            swap ^= kt;
            ConditionalSwap(swap, ref x2, ref x3);
            ConditionalSwap(swap, ref z2, ref z3);
            swap = kt;

            BigInteger a = ModP(x2 + z2);
            BigInteger aa = ModP(a * a);
            BigInteger b = ModP(x2 - z2);
            BigInteger bb = ModP(b * b);
            BigInteger e = ModP(aa - bb);
            BigInteger c = ModP(x3 + z3);
            BigInteger d = ModP(x3 - z3);
            BigInteger da = ModP(d * a);
            BigInteger cb = ModP(c * b);

            BigInteger daPlusCb = ModP(da + cb);
            BigInteger daMinusCb = ModP(da - cb);
            x3 = ModP(daPlusCb * daPlusCb);
            z3 = ModP(x1 * ModP(daMinusCb * daMinusCb));
            x2 = ModP(aa * bb);
            z2 = ModP(e * ModP(aa + ModP(Curve25519A24 * e)));
        }

        ConditionalSwap(swap, ref x2, ref x3);
        ConditionalSwap(swap, ref z2, ref z3);

        BigInteger result = ModP(x2 * BigInteger.ModPow(z2, Curve25519Prime - 2, Curve25519Prime));
        return EncodeLittleEndian32(result);
    }

    public static bool IsAllZero(ReadOnlySpan<byte> data)
    {
        int acc = 0;
        foreach (byte b in data)
        {
            acc |= b;
        }

        return acc == 0;
    }

    public static byte[] DerivePairingWrapKey(ReadOnlySpan<byte> x25519Shared, string pairingCode)
    {
        byte[] salt = Encoding.UTF8.GetBytes(pairingCode);
        byte[] info = Encoding.UTF8.GetBytes("isla-pair-v1");
        byte[] output = new byte[KeyByteLength];
        HKDF.DeriveKey(HashAlgorithmName.SHA256, x25519Shared, output, salt, info);
        return output;
    }

    public static byte[] DeriveSessionKey(
        ReadOnlySpan<byte> x25519Shared,
        ReadOnlySpan<byte> deviceSecret,
        ReadOnlySpan<byte> serverNonce,
        ReadOnlySpan<byte> clientNonce)
    {
        byte[] ikm = new byte[x25519Shared.Length + deviceSecret.Length];
        x25519Shared.CopyTo(ikm);
        deviceSecret.CopyTo(ikm.AsSpan(x25519Shared.Length));

        byte[] salt = new byte[serverNonce.Length + clientNonce.Length];
        serverNonce.CopyTo(salt);
        clientNonce.CopyTo(salt.AsSpan(serverNonce.Length));

        byte[] info = Encoding.UTF8.GetBytes("isla-session-v1");
        try
        {
            byte[] output = new byte[KeyByteLength];
            HKDF.DeriveKey(HashAlgorithmName.SHA256, ikm, output, salt, info);
            return output;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(ikm);
        }
    }

    public static byte[] ComputeAuthMac(
        ReadOnlySpan<byte> deviceSecret,
        string deviceId,
        ReadOnlySpan<byte> serverNonce,
        ReadOnlySpan<byte> clientNonce,
        ReadOnlySpan<byte> clientEphemeralPub,
        ReadOnlySpan<byte> serverEphemeralPub)
    {
        string transcript = string.Join('|',
            "isla-auth-v1",
            deviceId,
            Convert.ToBase64String(serverNonce),
            Convert.ToBase64String(clientNonce),
            Convert.ToBase64String(clientEphemeralPub),
            Convert.ToBase64String(serverEphemeralPub));
        return HMACSHA256.HashData(deviceSecret, Encoding.UTF8.GetBytes(transcript));
    }

    public static bool VerifyAuthMac(
        ReadOnlySpan<byte> deviceSecret,
        string deviceId,
        ReadOnlySpan<byte> serverNonce,
        ReadOnlySpan<byte> clientNonce,
        ReadOnlySpan<byte> clientEphemeralPub,
        ReadOnlySpan<byte> serverEphemeralPub,
        ReadOnlySpan<byte> candidateMac)
    {
        byte[] expected = ComputeAuthMac(
            deviceSecret,
            deviceId,
            serverNonce,
            clientNonce,
            clientEphemeralPub,
            serverEphemeralPub);
        return candidateMac.Length == expected.Length &&
               CryptographicOperations.FixedTimeEquals(expected, candidateMac);
    }

    public static byte[] EncryptFrame(
        ReadOnlySpan<byte> key,
        string directionTag,
        ulong sequence,
        string contextId,
        ReadOnlySpan<byte> plaintext)
    {
        byte[] nonce = BuildNonce(directionTag, sequence);
        byte[] aad = Encoding.UTF8.GetBytes($"{contextId}|{directionTag}|{sequence}");
        byte[] combined = new byte[plaintext.Length + TagByteLength];

        using AesGcm gcm = new(key, TagByteLength);
        gcm.Encrypt(
            nonce,
            plaintext,
            combined.AsSpan(0, plaintext.Length),
            combined.AsSpan(plaintext.Length, TagByteLength),
            aad);
        return combined;
    }

    public static byte[] DecryptFrame(
        ReadOnlySpan<byte> key,
        string directionTag,
        ulong sequence,
        string contextId,
        ReadOnlySpan<byte> ciphertextPlusTag)
    {
        if (ciphertextPlusTag.Length < TagByteLength)
        {
            throw new CryptographicException("Encrypted frame is truncated.");
        }

        byte[] nonce = BuildNonce(directionTag, sequence);
        byte[] aad = Encoding.UTF8.GetBytes($"{contextId}|{directionTag}|{sequence}");
        int plainLen = ciphertextPlusTag.Length - TagByteLength;
        byte[] plaintext = new byte[plainLen];

        using AesGcm gcm = new(key, TagByteLength);
        gcm.Decrypt(
            nonce,
            ciphertextPlusTag[..plainLen],
            ciphertextPlusTag[plainLen..],
            plaintext,
            aad);
        return plaintext;
    }

    private static byte[] BuildNonce(string directionTag, ulong sequence)
    {
        byte[] nonce = new byte[NonceByteLength];
        byte[] prefix = Encoding.ASCII.GetBytes(directionTag);
        prefix.AsSpan(0, Math.Min(4, prefix.Length)).CopyTo(nonce);
        BinaryPrimitives.WriteUInt64LittleEndian(nonce.AsSpan(4, 8), sequence);
        return nonce;
    }

    private static void ClampX25519Scalar(byte[] scalar)
    {
        scalar[0] &= 248;
        scalar[31] &= 127;
        scalar[31] |= 64;
    }

    private static void ConditionalSwap(int swap, ref BigInteger a, ref BigInteger b)
    {
        if (swap != 0)
        {
            (a, b) = (b, a);
        }
    }

    private static BigInteger ModP(BigInteger v)
    {
        BigInteger r = v % Curve25519Prime;
        return r.Sign < 0 ? r + Curve25519Prime : r;
    }

    private static BigInteger DecodeLittleEndian(byte[] bytes) =>
        new(bytes, isUnsigned: true, isBigEndian: false);

    private static byte[] EncodeLittleEndian32(BigInteger value)
    {
        byte[] raw = value.ToByteArray(isUnsigned: true, isBigEndian: false);
        byte[] fixed32 = new byte[KeyByteLength];
        Array.Copy(raw, 0, fixed32, 0, Math.Min(raw.Length, KeyByteLength));
        return fixed32;
    }

    private static byte[] BuildBasePoint()
    {
        byte[] u = new byte[KeyByteLength];
        u[0] = 9;
        return u;
    }
}
