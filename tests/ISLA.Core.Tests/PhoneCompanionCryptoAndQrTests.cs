using System.Security.Cryptography;
using System.Text;
using ISLA.Core.Modules;
using Xunit;

namespace ISLA.Core.Tests;

public sealed class PhoneCompanionCryptoAndQrTests
{
    [Fact]
    public void X25519MatchesRfc7748OfficialTestVector()
    {
        // RFC 7748 Section 6.1 official Diffie-Hellman vector
        byte[] alicePriv = Convert.FromHexString("77076d0a7318a57d3c16c17251b26645df4c2f87ebc0992ab177fba51db92c2a");
        byte[] aliceExpectedPub = Convert.FromHexString("8520f0098930a754748b7ddcb43ef75a0dbf3a0d26381af4eba4a98eaa9b4e6a");
        byte[] bobPriv = Convert.FromHexString("5dab087e624a8a4b79e17f8b83800ee66f3bb1292618b6fd1c2f8b27ff88e0eb");
        byte[] bobExpectedPub = Convert.FromHexString("de9edb7d7b7dc1b4d35b61c2ece435373f8343c85b78674dadfc7e146f882b4f");
        byte[] expectedShared = Convert.FromHexString("4a5d9d5ba4ce2de1728e3bf480350f25e07e21c947d19e3376f09b3c1e161742");

        byte[] alicePub = CompanionSessionCrypto.ComputeX25519PublicKey(alicePriv);
        byte[] bobPub = CompanionSessionCrypto.ComputeX25519PublicKey(bobPriv);
        Assert.Equal(aliceExpectedPub, alicePub);
        Assert.Equal(bobExpectedPub, bobPub);

        byte[] sharedA = CompanionSessionCrypto.ComputeX25519SharedSecret(alicePriv, bobPub);
        byte[] sharedB = CompanionSessionCrypto.ComputeX25519SharedSecret(bobPriv, alicePub);
        Assert.Equal(expectedShared, sharedA);
        Assert.Equal(expectedShared, sharedB);
    }

    [Fact]
    public void SessionAeadEncryptsDecryptsAndRejectsTamperingAndWrongSequence()
    {
        (byte[] cPriv, byte[] cPub) = CompanionSessionCrypto.GenerateX25519KeyPair();
        (byte[] sPriv, byte[] sPub) = CompanionSessionCrypto.GenerateX25519KeyPair();
        byte[] sharedC = CompanionSessionCrypto.ComputeX25519SharedSecret(cPriv, sPub);
        byte[] sharedS = CompanionSessionCrypto.ComputeX25519SharedSecret(sPriv, cPub);
        Assert.Equal(sharedC, sharedS);

        byte[] secret = CompanionSessionCrypto.GenerateRandomBytes(32);
        byte[] sNonce = CompanionSessionCrypto.GenerateRandomBytes(32);
        byte[] cNonce = CompanionSessionCrypto.GenerateRandomBytes(32);

        byte[] mac = CompanionSessionCrypto.ComputeAuthMac(secret, "dev-1", sNonce, cNonce, cPub, sPub);
        Assert.True(CompanionSessionCrypto.VerifyAuthMac(secret, "dev-1", sNonce, cNonce, cPub, sPub, mac));

        byte[] key = CompanionSessionCrypto.DeriveSessionKey(sharedS, secret, sNonce, cNonce);
        byte[] plaintext = Encoding.UTF8.GetBytes("{\"cmd\":\"media.command\",\"action\":\"play-pause\"}");
        byte[] sealedBytes = CompanionSessionCrypto.EncryptFrame(key, "C2S", 1, "dev-1", plaintext);

        byte[] opened = CompanionSessionCrypto.DecryptFrame(key, "C2S", 1, "dev-1", sealedBytes);
        Assert.Equal(plaintext, opened);

        // Wrong sequence or direction or flipped bit fails AEAD authentication tag
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            CompanionSessionCrypto.DecryptFrame(key, "C2S", 2, "dev-1", sealedBytes));
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            CompanionSessionCrypto.DecryptFrame(key, "S2C", 1, "dev-1", sealedBytes));

        byte[] tampered = (byte[])sealedBytes.Clone();
        tampered[0] ^= 0x01;
        Assert.Throws<AuthenticationTagMismatchException>(() =>
            CompanionSessionCrypto.DecryptFrame(key, "C2S", 1, "dev-1", tampered));
    }

    [Fact]
    public void QrEncoderGeneratesValidFinderTimingAndVersionSizing()
    {
        bool[,] v1 = QrMatrixEncoder.Encode("http://a.io/p1");
        Assert.Equal(21, v1.GetLength(0));
        Assert.Equal(21, v1.GetLength(1));

        // 7x7 finder corners and dark module at (8, 4*1 + 9 = 13)
        Assert.True(v1[0, 0]);
        Assert.False(v1[1, 1]);
        Assert.True(v1[3, 3]);
        Assert.True(v1[8, 13]);
        Assert.True(v1[8, 6]);
        Assert.False(v1[9, 6]);

        bool[,] v2 = QrMatrixEncoder.Encode("http://a.io/?p=1");
        Assert.Equal(25, v2.GetLength(0));

        bool[,] v3 = QrMatrixEncoder.Encode("https://192.168.1.42:58420/?pair=482910");
        Assert.Equal(29, v3.GetLength(0));
        Assert.True(v3[8, 21]); // dark module (4*3 + 9)

        Assert.Throws<ArgumentException>(() => QrMatrixEncoder.Encode(new string('A', 120)));
    }
}
