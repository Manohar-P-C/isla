using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.Security.Cryptography;

namespace ISLA.Windows;

/// <summary>
/// Encrypts and decrypts local companion secrets (device secrets, TLS private keys) using Windows DPAPI.
/// </summary>
public interface ISecretProtector
{
    byte[] Protect(ReadOnlySpan<byte> plaintext, string purposeContext);

    byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purposeContext);
}

/// <summary>
/// CurrentUser-scoped Windows Data Protection API (DPAPI) wrapper using Win32 <c>CryptProtectData</c>
/// with purpose-bound entropy so protected blobs cannot be replayed across subsystems.
/// </summary>
public sealed unsafe class Win32SecretProtector : ISecretProtector
{
    private const uint CryptProtectUiForbidden = 0x1;

    public byte[] Protect(ReadOnlySpan<byte> plaintext, string purposeContext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purposeContext);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI protection requires Windows.");
        }

        byte[] entropy = ComputePurposeEntropy(purposeContext);
        byte[] inputCopy = plaintext.ToArray();
        CRYPT_INTEGER_BLOB outBlob = default;

        try
        {
            fixed (byte* pIn = inputCopy)
            fixed (byte* pEnt = entropy)
            {
                CRYPT_INTEGER_BLOB inBlob = new()
                {
                    cbData = (uint)inputCopy.Length,
                    pbData = inputCopy.Length > 0 ? pIn : null,
                };
                CRYPT_INTEGER_BLOB entBlob = new()
                {
                    cbData = (uint)entropy.Length,
                    pbData = pEnt,
                };

                if (!PInvoke.CryptProtectData(
                    in inBlob,
                    "ISLA Phone Companion Secret",
                    entBlob,
                    null,
                    CryptProtectUiForbidden,
                    out outBlob))
                {
                    throw new CryptographicException("DPAPI CryptProtectData failed.", new Win32Exception(Marshal.GetLastWin32Error()));
                }
            }

            if (outBlob.pbData is null || outBlob.cbData == 0)
            {
                return [];
            }

            byte[] result = new byte[outBlob.cbData];
            Marshal.Copy((nint)outBlob.pbData, result, 0, (int)outBlob.cbData);
            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(inputCopy);
            if (outBlob.pbData is not null)
            {
                _ = PInvoke.LocalFree((HLOCAL)outBlob.pbData);
            }
        }
    }

    public byte[] Unprotect(ReadOnlySpan<byte> protectedData, string purposeContext)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purposeContext);

        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException("DPAPI protection requires Windows.");
        }

        if (protectedData.IsEmpty)
        {
            throw new CryptographicException("Protected secret payload cannot be empty.");
        }

        byte[] entropy = ComputePurposeEntropy(purposeContext);
        byte[] inputCopy = protectedData.ToArray();
        CRYPT_INTEGER_BLOB outBlob = default;

        try
        {
            fixed (byte* pIn = inputCopy)
            fixed (byte* pEnt = entropy)
            {
                CRYPT_INTEGER_BLOB inBlob = new()
                {
                    cbData = (uint)inputCopy.Length,
                    pbData = pIn,
                };
                CRYPT_INTEGER_BLOB entBlob = new()
                {
                    cbData = (uint)entropy.Length,
                    pbData = pEnt,
                };

                if (!PInvoke.CryptUnprotectData(
                    in inBlob,
                    entBlob,
                    null,
                    CryptProtectUiForbidden,
                    out outBlob))
                {
                    throw new CryptographicException("DPAPI CryptUnprotectData failed.", new Win32Exception(Marshal.GetLastWin32Error()));
                }
            }

            if (outBlob.pbData is null || outBlob.cbData == 0)
            {
                return [];
            }

            byte[] result = new byte[outBlob.cbData];
            Marshal.Copy((nint)outBlob.pbData, result, 0, (int)outBlob.cbData);
            return result;
        }
        finally
        {
            if (outBlob.pbData is not null)
            {
                _ = PInvoke.LocalFree((HLOCAL)outBlob.pbData);
            }
        }
    }

    private static byte[] ComputePurposeEntropy(string purposeContext) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"isla-dpapi-v1:{purposeContext}"));
}
