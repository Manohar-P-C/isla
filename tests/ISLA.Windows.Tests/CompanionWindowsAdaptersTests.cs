using System.Net.NetworkInformation;
using System.Security.Cryptography;
using Xunit;

namespace ISLA.Windows.Tests;

public sealed class CompanionWindowsAdaptersTests
{
    [Fact]
    public void SecretProtectorRoundtripsSecretsAndRejectsMismatchedPurposeOrTampering()
    {
        Win32SecretProtector protector = new();
        byte[] secret = RandomNumberGenerator.GetBytes(32);

        byte[] protectedBytes = protector.Protect(secret, "phone-device-secret");
        Assert.NotEmpty(protectedBytes);
        Assert.NotEqual(secret, protectedBytes);

        byte[] restored = protector.Unprotect(protectedBytes, "phone-device-secret");
        Assert.Equal(secret, restored);

        Assert.Throws<CryptographicException>(() => protector.Unprotect(protectedBytes, "other-purpose"));

        byte[] tampered = (byte[])protectedBytes.Clone();
        tampered[^1] ^= 0xFF;
        Assert.Throws<CryptographicException>(() => protector.Unprotect(tampered, "phone-device-secret"));
    }

    [Fact]
    public void NetworkDiscoveryPrioritizesPhysicalRfc1918WifiOverVirtualAdapters()
    {
        int physicalWifi = LocalNetworkDiscoveryService.ScoreAddress(
            [192, 168, 1, 25],
            NetworkInterfaceType.Wireless80211,
            hasGateway: true,
            isVirtual: false);

        int virtualSwitch = LocalNetworkDiscoveryService.ScoreAddress(
            [172, 22, 160, 1],
            NetworkInterfaceType.Ethernet,
            hasGateway: false,
            isVirtual: true);

        Assert.True(physicalWifi > virtualSwitch);

        using LocalNetworkDiscoveryService discovery = new();
        IReadOnlyList<string> ips = discovery.GetActiveLanIPv4Addresses();
        Assert.NotEmpty(ips);
        Assert.All(ips, ip => Assert.False(string.IsNullOrWhiteSpace(ip)));
    }

    [Fact]
    public void RemoteInputServiceEnforcesStrictKeyAllowlistAndPointerClamping()
    {
        Assert.True(Win32RemoteInputService.IsKeyAllowlisted("enter"));
        Assert.True(Win32RemoteInputService.IsKeyAllowlisted("MEDIA_PLAY_PAUSE"));
        Assert.True(Win32RemoteInputService.IsKeyAllowlisted("volume_up"));

        Assert.False(Win32RemoteInputService.IsKeyAllowlisted("lwin"));
        Assert.False(Win32RemoteInputService.IsKeyAllowlisted("ctrl+alt+del"));
        Assert.False(Win32RemoteInputService.IsKeyAllowlisted("alt+f4"));
        Assert.False(Win32RemoteInputService.IsKeyAllowlisted("f12"));
        Assert.False(Win32RemoteInputService.IsKeyAllowlisted(""));

        (int dx, int dy) = Win32RemoteInputService.ClampPointerDelta(9000, -9000);
        Assert.Equal(Win32RemoteInputService.MaxPointerDelta, dx);
        Assert.Equal(-Win32RemoteInputService.MaxPointerDelta, dy);

        Win32RemoteInputService input = new();
        Assert.False(input.SendAllowlistedKey("ctrl+alt+del"));
        Assert.False(input.SendUnicodeText("\n\t\r"));
    }
}
