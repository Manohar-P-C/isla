using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ISLA.Core;
using ISLA.Core.Modules;
using ISLA.Modules.Media;
using ISLA.Modules.PhoneDeck;
using ISLA.Storage;
using ISLA.Windows;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ISLA.Modules.Tests;

public sealed class PhoneDeckModuleTests : IDisposable
{
    private readonly string _tempRoot;
    private readonly string _downloadsDir;
    private readonly AppPaths _paths;
    private readonly SqlitePhoneCompanionStore _store;

    public PhoneDeckModuleTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"isla-pdeck-test-{Guid.NewGuid():N}");
        _downloadsDir = Path.Combine(_tempRoot, "downloads");
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(_downloadsDir);

        _paths = new AppPaths(_tempRoot);
        new SqliteStorageInitializer(new StorageOptions(_paths.DatabasePath))
            .InitializeAsync(CancellationToken.None)
            .GetAwaiter()
            .GetResult();
        _store = new SqlitePhoneCompanionStore(new StorageOptions(_paths.DatabasePath));
    }

    public void Dispose()
    {
        _store.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_tempRoot))
        {
            Directory.Delete(_tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ServesCompanionPwaOverHttpAndTlsWithRateLimitedSingleUsePairing()
    {
        TestHarness h = CreateHarness();
        using PhoneDeckModule module = h.Module;
        await module.InitializeAsync(h.Context);

        Assert.True(module.IsServerRunning);
        int port = module.ActiveListenPort;
        Assert.True(port > 0);

        using HttpClient http = new();
        HttpResponseMessage indexRes = await http.GetAsync($"http://127.0.0.1:{port}/");
        Assert.Equal(HttpStatusCode.OK, indexRes.StatusCode);
        string html = await indexRes.Content.ReadAsStringAsync();
        Assert.Contains("ISLA PC Deck", html, StringComparison.Ordinal);

        HttpResponseMessage manifestRes = await http.GetAsync($"http://127.0.0.1:{port}/manifest.webmanifest");
        Assert.Equal(HttpStatusCode.OK, manifestRes.StatusCode);

        HttpResponseMessage cryptoRes = await http.GetAsync($"http://127.0.0.1:{port}/crypto.js");
        Assert.Equal(HttpStatusCode.OK, cryptoRes.StatusCode);

        // Verify TLS (https://) auto-detection on the exact same port via SslStream
        using HttpClientHandler tlsHandler = new()
        {
            ServerCertificateCustomValidationCallback = (_, _, _, _) => true,
        };
        using HttpClient https = new(tlsHandler);
        HttpResponseMessage tlsRes = await https.GetAsync($"https://127.0.0.1:{port}/sw.js");
        Assert.Equal(HttpStatusCode.OK, tlsRes.StatusCode);

        // Pairing info is inactive before StartPairingActionId
        HttpResponseMessage prePairInfo = await http.GetAsync($"http://127.0.0.1:{port}/api/pair/info");
        Assert.Equal(HttpStatusCode.NotFound, prePairInfo.StatusCode);

        // Start pairing and trigger 5-attempt lockout
        await module.HandleActionAsync(PhoneDeckModule.StartPairingActionId);
        PhoneDeckViewPayload payload = Assert.IsType<PhoneDeckViewPayload>(module.GetSnapshot().DetailModel);
        Assert.NotNull(payload.ActivePairing);
        Assert.NotNull(payload.QrModules);

        (_, byte[] wrongPub) = CompanionSessionCrypto.GenerateX25519KeyPair();
        for (int attempt = 0; attempt < 5; attempt++)
        {
            HttpResponseMessage bad = await http.PostAsJsonAsync($"http://127.0.0.1:{port}/api/pair", new
            {
                pairingCode = "999999",
                deviceName = "Rogue",
                clientEphemeralPub = Convert.ToBase64String(wrongPub),
            });
            Assert.Equal(attempt == 4 ? HttpStatusCode.TooManyRequests : HttpStatusCode.Unauthorized, bad.StatusCode);
        }

        Assert.Null(Assert.IsType<PhoneDeckViewPayload>(module.GetSnapshot().DetailModel).ActivePairing);

        // New pairing code pairs once, stores DPAPI blob, and invalidates single-use code immediately
        await module.HandleActionAsync(PhoneDeckModule.StartPairingActionId);
        string activeCode = Assert.IsType<PhoneDeckViewPayload>(module.GetSnapshot().DetailModel).ActivePairing!.PairingCode;

        (string deviceId, byte[] secret) = await PairClientAsync(http, $"http://127.0.0.1:{port}", activeCode, "Pixel Test");
        Assert.False(string.IsNullOrWhiteSpace(deviceId));
        Assert.Equal(32, secret.Length);

        IReadOnlyList<PairedDeviceStoredRecord> stored = await _store.LoadDevicesAsync();
        Assert.Single(stored);
        Assert.Equal("Pixel Test", stored[0].DeviceName);
        Assert.NotEqual(Convert.ToBase64String(secret), stored[0].ProtectedSecretBase64);

        // Reusing same code immediately fails 403
        HttpResponseMessage reuseRes = await http.PostAsJsonAsync($"http://127.0.0.1:{port}/api/pair", new
        {
            pairingCode = activeCode,
            deviceName = "Replay",
            clientEphemeralPub = Convert.ToBase64String(wrongPub),
        });
        Assert.Equal(HttpStatusCode.Forbidden, reuseRes.StatusCode);
    }

    [Fact]
    public async Task RejectsUnauthorizedBadMacReplayTamperingAndEnforcesPermissionsAndRevocation()
    {
        TestHarness h = CreateHarness();
        using PhoneDeckModule module = h.Module;
        await module.InitializeAsync(h.Context);
        await module.HandleActionAsync(PhoneDeckModule.StartPairingActionId);

        int port = module.ActiveListenPort;
        string code = Assert.IsType<PhoneDeckViewPayload>(module.GetSnapshot().DetailModel).ActivePairing!.PairingCode;
        using HttpClient http = new();
        (string deviceId, byte[] secret) = await PairClientAsync(http, $"http://127.0.0.1:{port}", code, "Galaxy Ultra");

        // 1. Unknown device fails auth
        await AssertAuthFailsAsync($"ws://127.0.0.1:{port}/ws", "unknown-id", secret);

        // 2. Bad HMAC fails auth
        byte[] badSecret = CompanionSessionCrypto.GenerateRandomBytes(32);
        await AssertAuthFailsAsync($"ws://127.0.0.1:{port}/ws", deviceId, badSecret);

        // 3. Valid E2EE session: media works, input rejected until enabled on desktop
        await using TestCompanionWsClient client = await TestCompanionWsClient.ConnectAsync($"ws://127.0.0.1:{port}/ws", deviceId, secret);
        Assert.False(client.InitialPermissions.AllowInput);
        Assert.True(client.InitialPermissions.AllowMedia);

        await client.SendEncryptedAsync(new { t = "media.command", action = "play-pause" });
        JsonElement mediaState = await client.ReceiveEncryptedJsonAsync();
        Assert.Equal("state", mediaState.GetProperty("t").GetString());
        Assert.Equal(1, h.Media.PlayPauseCalls);

        await client.SendEncryptedAsync(new { t = "media.command", action = "set-volume", value = 72 });
        _ = await client.ReceiveEncryptedJsonAsync();
        Assert.Equal(72, h.SysControl.Volume);

        // Input denied cleanly while AllowInput == false
        await client.SendEncryptedAsync(new { t = "input.pointer", kind = "click", button = "left" });
        JsonElement denied = await client.ReceiveEncryptedJsonAsync();
        Assert.Equal("error", denied.GetProperty("t").GetString());
        Assert.Empty(h.RemoteInput.Clicks);

        // Authorize input on desktop and verify mouse/keyboard flow
        await module.HandleActionAsync($"{PhoneDeckModule.ToggleInputPermPrefix}{deviceId}");
        JsonElement permPush = await client.ReceiveEncryptedJsonAsync();
        Assert.True(permPush.GetProperty("permissions").GetProperty("allowInput").GetBoolean());

        await client.SendEncryptedAsync(new { t = "input.pointer", kind = "move", dx = 25, dy = -12 });
        await client.SendEncryptedAsync(new { t = "input.key", text = "hi" });
        await WaitUntilAsync(() => h.RemoteInput.Moves.Count == 1 && h.RemoteInput.Texts.Count == 1);

        // Replay duplicate sequence num closes connection cleanly
        await client.ReplayLastRawEnvelopeAsync();
        WebSocketReceiveResult replayClose = await client.ReceiveRawCloseAsync();
        Assert.Equal(WebSocketMessageType.Close, replayClose.MessageType);

        // Reconnect succeeds, then desktop revokes device -> disconnects immediately with 4003
        await using TestCompanionWsClient client2 = await TestCompanionWsClient.ConnectAsync($"ws://127.0.0.1:{port}/ws", deviceId, secret);
        await module.HandleActionAsync($"{PhoneDeckModule.RevokeDevicePrefix}{deviceId}");
        WebSocketReceiveResult revokedClose = await client2.ReceiveRawCloseAsync();
        Assert.Equal(WebSocketMessageType.Close, revokedClose.MessageType);
        Assert.Equal((WebSocketCloseStatus)4003, revokedClose.CloseStatus);

        // Revoked credential cannot reconnect
        await AssertAuthFailsAsync($"ws://127.0.0.1:{port}/ws", deviceId, secret);
    }

    [Fact]
    public async Task HandlesConfirmedFileTransfersSanitizationNetworkChangesAndReconnects()
    {
        TestHarness h = CreateHarness();
        using PhoneDeckModule module = h.Module;
        await module.InitializeAsync(h.Context);
        await module.HandleActionAsync(PhoneDeckModule.StartPairingActionId);

        int port = module.ActiveListenPort;
        string code = Assert.IsType<PhoneDeckViewPayload>(module.GetSnapshot().DetailModel).ActivePairing!.PairingCode;
        using HttpClient http = new();
        (string deviceId, byte[] secret) = await PairClientAsync(http, $"http://127.0.0.1:{port}", code, "Phone");

        await using (TestCompanionWsClient client = await TestCompanionWsClient.ConnectAsync($"ws://127.0.0.1:{port}/ws", deviceId, secret))
        {
            byte[] fileBytes = Encoding.UTF8.GetBytes("ISLA confirmed encrypted file transfer content!");
            string sha = Convert.ToHexString(SHA256.HashData(fileBytes)).ToLowerInvariant();
            string tid1 = "tx-reject-test";

            // Attempt path traversal filename
            await client.SendEncryptedAsync(new
            {
                t = "file.offer",
                transferId = tid1,
                fileName = "../../Windows/System32/notes.txt",
                byteSize = fileBytes.Length,
                sha256Hex = sha,
            });
            _ = await client.ReceiveEncryptedJsonAsync(); // Receiving

            await client.SendEncryptedAsync(new
            {
                t = "file.chunk",
                transferId = tid1,
                index = 0,
                dataB64 = Convert.ToBase64String(fileBytes),
                isLast = true,
            });
            JsonElement pending = await client.ReceiveEncryptedJsonAsync();
            Assert.Equal("PendingConfirmation", pending.GetProperty("state").GetString());
            Assert.Equal("notes.txt", pending.GetProperty("fileName").GetString());
            Assert.Empty(Directory.GetFiles(_downloadsDir));

            // Desktop rejects -> cleans temp staged file & notifies phone
            await module.HandleActionAsync($"{PhoneDeckModule.RejectTransferPrefix}{tid1}");
            JsonElement rejected = await client.ReceiveEncryptedJsonAsync();
            Assert.Equal("Rejected", rejected.GetProperty("state").GetString());
            Assert.Empty(Directory.GetFiles(Path.Combine(_paths.DataDirectory, "incoming")));

            // Upload again and Accept -> verifies SHA256 & moves safely to Downloads
            string tid2 = "tx-accept-test";
            await client.SendEncryptedAsync(new { t = "file.offer", transferId = tid2, fileName = "notes.txt", byteSize = fileBytes.Length, sha256Hex = sha });
            _ = await client.ReceiveEncryptedJsonAsync();
            await client.SendEncryptedAsync(new { t = "file.chunk", transferId = tid2, index = 0, dataB64 = Convert.ToBase64String(fileBytes), isLast = true });
            _ = await client.ReceiveEncryptedJsonAsync();

            await module.HandleActionAsync($"{PhoneDeckModule.AcceptTransferPrefix}{tid2}");
            JsonElement completed = await client.ReceiveEncryptedJsonAsync();
            Assert.Equal("Completed", completed.GetProperty("state").GetString());

            string savedFile = Path.Combine(_downloadsDir, "notes.txt");
            Assert.True(File.Exists(savedFile));
            Assert.Equal(fileBytes, await File.ReadAllBytesAsync(savedFile));
        }

        // Network address change updates endpoint cleanly and reconnect succeeds without restarting module
        await module.HandleActionAsync(PhoneDeckModule.StartPairingActionId);
        h.Network.SetAddresses(["192.168.88.42"]);
        await WaitUntilAsync(() =>
            module.GetSnapshot().DetailModel is PhoneDeckViewPayload p &&
            string.Equals(p.SelectedLanEndpoint, "192.168.88.42", StringComparison.Ordinal));

        Assert.True(module.IsServerRunning);
        await using TestCompanionWsClient reconnected = await TestCompanionWsClient.ConnectAsync($"ws://127.0.0.1:{port}/ws", deviceId, secret);
        await reconnected.SendEncryptedAsync(new { t = "media.command", action = "next" });
        JsonElement afterReconnect = await reconnected.ReceiveEncryptedJsonAsync();
        Assert.Equal("state", afterReconnect.GetProperty("t").GetString());
    }

    private TestHarness CreateHarness()
    {
        FakeNetworkDiscovery net = new(["192.168.1.50"]);
        FakeRemoteInput input = new();
        FakeMediaBackend media = new();
        FakeSystemControl sys = new();
        StubModuleContext ctx = new(PhoneDeckModule.ModuleId, "{ \"isServerEnabled\": true, \"listenPort\": 0 }");

        PhoneDeckModule module = new(
            _store,
            new Win32SecretProtector(),
            net,
            input,
            media,
            sys,
            _paths,
            TimeProvider.System,
            _downloadsDir);

        return new TestHarness(module, net, input, media, sys, ctx);
    }

    private static async Task<(string DeviceId, byte[] Secret)> PairClientAsync(
        HttpClient http,
        string baseUrl,
        string pairingCode,
        string deviceName)
    {
        JsonElement info = await http.GetFromJsonAsync<JsonElement>($"{baseUrl}/api/pair/info");
        byte[] serverPub = Convert.FromBase64String(info.GetProperty("serverEphemeralPub").GetString()!);
        (byte[] cPriv, byte[] cPub) = CompanionSessionCrypto.GenerateX25519KeyPair();

        HttpResponseMessage res = await http.PostAsJsonAsync($"{baseUrl}/api/pair", new
        {
            pairingCode,
            deviceName,
            clientEphemeralPub = Convert.ToBase64String(cPub),
        });
        res.EnsureSuccessStatusCode();

        JsonElement pairBody = await res.Content.ReadFromJsonAsync<JsonElement>();
        string deviceId = pairBody.GetProperty("deviceId").GetString()!;
        byte[] wrapped = Convert.FromBase64String(pairBody.GetProperty("wrappedSecret").GetString()!);

        byte[] shared = CompanionSessionCrypto.ComputeX25519SharedSecret(cPriv, serverPub);
        byte[] wrapKey = CompanionSessionCrypto.DerivePairingWrapKey(shared, pairingCode);
        byte[] innerPlain = CompanionSessionCrypto.DecryptFrame(wrapKey, "PAIR", 1, deviceId, wrapped);
        JsonElement inner = JsonSerializer.Deserialize<JsonElement>(innerPlain);
        byte[] secret = Convert.FromBase64String(inner.GetProperty("deviceSecretB64").GetString()!);
        return (deviceId, secret);
    }

    private static async Task AssertAuthFailsAsync(string wsUrl, string deviceId, byte[] secret)
    {
        using ClientWebSocket ws = new();
        await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);

        string helloJson = await ReadWsTextAsync(ws);
        JsonElement hello = JsonSerializer.Deserialize<JsonElement>(helloJson);
        byte[] serverNonce = Convert.FromBase64String(hello.GetProperty("serverNonce").GetString()!);
        byte[] serverPub = Convert.FromBase64String(hello.GetProperty("serverEphemeralPub").GetString()!);
        (byte[] cPriv, byte[] cPub) = CompanionSessionCrypto.GenerateX25519KeyPair();
        byte[] cNonce = CompanionSessionCrypto.GenerateRandomBytes(32);
        byte[] mac = CompanionSessionCrypto.ComputeAuthMac(secret, deviceId, serverNonce, cNonce, cPub, serverPub);

        string authJson = JsonSerializer.Serialize(new
        {
            t = "auth",
            deviceId,
            clientNonce = Convert.ToBase64String(cNonce),
            clientEphemeralPub = Convert.ToBase64String(cPub),
            mac = Convert.ToBase64String(mac),
        });
        await ws.SendAsync(Encoding.UTF8.GetBytes(authJson), WebSocketMessageType.Text, true, CancellationToken.None);

        string replyJson = await ReadWsTextAsync(ws);
        JsonElement reply = JsonSerializer.Deserialize<JsonElement>(replyJson);
        string t = reply.GetProperty("t").GetString()!;
        Assert.True(t is "auth.fail" or "revoked");
    }

    private static async Task<string> ReadWsTextAsync(WebSocket ws)
    {
        byte[] buf = new byte[16 * 1024];
        using MemoryStream ms = new();
        while (true)
        {
            WebSocketReceiveResult r = await ws.ReceiveAsync(buf, CancellationToken.None);
            ms.Write(buf, 0, r.Count);
            if (r.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> pred)
    {
        for (int i = 0; i < 40; i++)
        {
            if (pred())
            {
                return;
            }

            await Task.Delay(25);
        }

        Assert.True(pred(), "Condition timed out.");
    }

    private sealed record TestHarness(
        PhoneDeckModule Module,
        FakeNetworkDiscovery Network,
        FakeRemoteInput RemoteInput,
        FakeMediaBackend Media,
        FakeSystemControl SysControl,
        StubModuleContext Context);

    private sealed class TestCompanionWsClient : IAsyncDisposable
    {
        private readonly ClientWebSocket _ws;
        private readonly string _deviceId;
        private readonly byte[] _sessionKey;
        private ulong _txSeq;
        private string? _lastRawEnvelope;

        private TestCompanionWsClient(
            ClientWebSocket ws,
            string deviceId,
            byte[] sessionKey,
            (bool AllowMedia, bool AllowInput, bool AllowFiles) perms)
        {
            _ws = ws;
            _deviceId = deviceId;
            _sessionKey = sessionKey;
            InitialPermissions = perms;
        }

        public (bool AllowMedia, bool AllowInput, bool AllowFiles) InitialPermissions { get; }

        public static async Task<TestCompanionWsClient> ConnectAsync(string wsUrl, string deviceId, byte[] secret)
        {
            ClientWebSocket ws = new();
            await ws.ConnectAsync(new Uri(wsUrl), CancellationToken.None);

            JsonElement hello = JsonSerializer.Deserialize<JsonElement>(await ReadWsTextAsync(ws));
            byte[] serverNonce = Convert.FromBase64String(hello.GetProperty("serverNonce").GetString()!);
            byte[] serverPub = Convert.FromBase64String(hello.GetProperty("serverEphemeralPub").GetString()!);
            (byte[] cPriv, byte[] cPub) = CompanionSessionCrypto.GenerateX25519KeyPair();
            byte[] cNonce = CompanionSessionCrypto.GenerateRandomBytes(32);
            byte[] mac = CompanionSessionCrypto.ComputeAuthMac(secret, deviceId, serverNonce, cNonce, cPub, serverPub);
            byte[] shared = CompanionSessionCrypto.ComputeX25519SharedSecret(cPriv, serverPub);
            byte[] sessionKey = CompanionSessionCrypto.DeriveSessionKey(shared, secret, serverNonce, cNonce);

            string authJson = JsonSerializer.Serialize(new
            {
                t = "auth",
                deviceId,
                clientNonce = Convert.ToBase64String(cNonce),
                clientEphemeralPub = Convert.ToBase64String(cPub),
                mac = Convert.ToBase64String(mac),
            });
            await ws.SendAsync(Encoding.UTF8.GetBytes(authJson), WebSocketMessageType.Text, true, CancellationToken.None);

            JsonElement ok = JsonSerializer.Deserialize<JsonElement>(await ReadWsTextAsync(ws));
            Assert.Equal("auth.ok", ok.GetProperty("t").GetString());
            JsonElement perms = ok.GetProperty("permissions");
            return new TestCompanionWsClient(
                ws,
                deviceId,
                sessionKey,
                (perms.GetProperty("allowMedia").GetBoolean(), perms.GetProperty("allowInput").GetBoolean(), perms.GetProperty("allowFiles").GetBoolean()));
        }

        public async Task SendEncryptedAsync(object payload)
        {
            ulong seq = ++_txSeq;
            byte[] plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
            byte[] ct = CompanionSessionCrypto.EncryptFrame(_sessionKey, "C2S", seq, _deviceId, plain);
            string envJson = JsonSerializer.Serialize(new { seq, ct = Convert.ToBase64String(ct) });
            _lastRawEnvelope = envJson;
            await _ws.SendAsync(Encoding.UTF8.GetBytes(envJson), WebSocketMessageType.Text, true, CancellationToken.None);
        }

        public async Task ReplayLastRawEnvelopeAsync()
        {
            if (_lastRawEnvelope is not null)
            {
                await _ws.SendAsync(Encoding.UTF8.GetBytes(_lastRawEnvelope), WebSocketMessageType.Text, true, CancellationToken.None);
            }
        }

        public async Task<JsonElement> ReceiveEncryptedJsonAsync()
        {
            string raw = await ReadWsTextAsync(_ws);
            JsonElement env = JsonSerializer.Deserialize<JsonElement>(raw);
            ulong seq = env.GetProperty("seq").GetUInt64();
            byte[] ct = Convert.FromBase64String(env.GetProperty("ct").GetString()!);
            byte[] plain = CompanionSessionCrypto.DecryptFrame(_sessionKey, "S2C", seq, _deviceId, ct);
            return JsonSerializer.Deserialize<JsonElement>(plain);
        }

        public async Task<WebSocketReceiveResult> ReceiveRawCloseAsync()
        {
            byte[] buf = new byte[1024];
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(5));
            return await _ws.ReceiveAsync(buf, cts.Token);
        }

        public ValueTask DisposeAsync()
        {
            _ws.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeNetworkDiscovery(IReadOnlyList<string> initial) : INetworkDiscoveryService
    {
        private IReadOnlyList<string> _ips = initial;

        public event EventHandler? NetworkChanged;

        public IReadOnlyList<string> GetActiveLanIPv4Addresses() => _ips;

        public void SetAddresses(IReadOnlyList<string> next)
        {
            _ips = next;
            NetworkChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private sealed class FakeRemoteInput : IRemoteInputService
    {
        public List<(int Dx, int Dy)> Moves { get; } = [];
        public List<RemotePointerButton> Clicks { get; } = [];
        public List<string> Texts { get; } = [];

        public bool MovePointerRelative(int dx, int dy) { Moves.Add((dx, dy)); return true; }
        public bool ClickPointer(RemotePointerButton button) { Clicks.Add(button); return true; }
        public bool ScrollWheel(int deltaY) => true;
        public bool SendAllowlistedKey(string keyName) => Win32RemoteInputService.IsKeyAllowlisted(keyName);
        public bool SendUnicodeText(string text) { Texts.Add(text); return true; }
    }

    private sealed class FakeMediaBackend : IWindowsMediaBackend
    {
        public int PlayPauseCalls { get; private set; }
        public event EventHandler? SessionChanged { add { } remove { } }
        public Task InitializeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MediaBackendSessionState> ReadCurrentStateAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new MediaBackendSessionState(true, true, "Spotify", "Track One", "Artist", "Album", true, true, true, true, false, TimeSpan.Zero, TimeSpan.FromMinutes(3), null));
        public Task<bool> TogglePlayPauseAsync(CancellationToken cancellationToken = default) { PlayPauseCalls++; return Task.FromResult(true); }
        public Task<bool> SkipPreviousAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> SkipNextAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> SeekToAsync(TimeSpan position, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public void Dispose() { }
    }

    private sealed class FakeSystemControl : ISystemControlService
    {
        public int Volume { get; private set; } = 35;
        public bool Muted { get; private set; }

        public Task<SystemControlsViewPayload> ReadStatusAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new SystemControlsViewPayload(true, "Speakers", Volume, Muted, false, "Mic", false, false, true, 50, "LCD 50%", false, false, false, false, false, "Radios", null));
        public Task<bool> SetMasterVolumeAsync(int percent, CancellationToken cancellationToken = default) { Volume = percent; return Task.FromResult(true); }
        public Task<bool> SetOutputMutedAsync(bool muted, CancellationToken cancellationToken = default) { Muted = muted; return Task.FromResult(true); }
        public Task<bool> SetMicrophoneMutedAsync(bool muted, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> SetBrightnessAsync(int percent, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> SetRadioEnabledAsync(bool isWifi, bool enabled, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public bool TryOpenWindowsSettings(string targetUri, out string? errorMessage) { errorMessage = null; return true; }
    }

    private sealed class StubModuleContext(string moduleId, string initialJson) : IModuleContext
    {
        private string _settingsJson = initialJson;

        public string ModuleId { get; } = moduleId;
        public IIslaEventBus EventBus { get; } = new InMemoryIslaEventBus(NullLogger<InMemoryIslaEventBus>.Instance);
        public IModuleSettingsStore SettingsStore { get; } = new InMemoryModuleSettingsStore();
        public ILogger Logger => NullLogger.Instance;

        public Task<ModuleSettingsRecord> LoadSettingsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(new ModuleSettingsRecord(ModuleId, true, 80, _settingsJson));

        public Task SaveSettingsJsonAsync(string settingsJson, CancellationToken cancellationToken = default)
        {
            _settingsJson = settingsJson;
            return Task.CompletedTask;
        }

        public void PublishState(ModulePresentationSnapshot snapshot)
        {
        }
    }
}
