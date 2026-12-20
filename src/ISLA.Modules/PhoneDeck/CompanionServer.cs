using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using ISLA.Core.Modules;
using ISLA.Windows;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.PhoneDeck;

internal sealed record AuthenticatedDeviceContext(
    string DeviceId,
    string DeviceName,
    byte[] DeviceSecret);

internal interface ICompanionServerHandler
{
    Task<(int StatusCode, object Body)> HandlePairInfoAsync(CancellationToken cancellationToken);

    Task<(int StatusCode, object Body)> HandlePairExchangeAsync(PairRequestDto request, CancellationToken cancellationToken);

    Task<(AuthenticatedDeviceContext? Device, WsAuthResultDto? InitialState, bool IsRevoked)> AuthenticateSessionAsync(
        string deviceId,
        byte[] serverNonce,
        byte[] clientNonce,
        byte[] clientEphemeralPub,
        byte[] serverEphemeralPub,
        byte[] candidateMac,
        string? remoteEndpoint,
        CancellationToken cancellationToken);

    Task HandleClientCommandAsync(string deviceId, WsClientCommandDto command, Func<object, Task> sendEncryptedAsync, CancellationToken cancellationToken);

    Task OnSessionDisconnectedAsync(string deviceId, bool anyRemainingForDevice);
}

/// <summary>
/// Self-contained zero-admin LAN HTTP/HTTPS + RFC 6455 WebSocket server with first-byte TLS auto-detection
/// and X25519 + AES-256-GCM authenticated encrypted session transport.
/// </summary>
internal sealed partial class CompanionServer : IAsyncDisposable
{
    private const int MaxHeaderBytes = 16 * 1024;
    private const int MaxPairBodyBytes = 8 * 1024;
    private const int MaxWsFrameBytes = 512 * 1024;
    private const string WebSocketMagicGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";

    private static readonly Assembly ModulesAssembly = typeof(CompanionServer).Assembly;

    private readonly ICompanionServerHandler _handler;
    private readonly ISecretProtector _protector;
    private readonly INetworkDiscoveryService _networkDiscovery;
    private readonly string? _certStoragePath;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _lifecycleGate = new(1, 1);
    private readonly ConcurrentDictionary<string, ActiveWsSession> _sessions = new(StringComparer.Ordinal);

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoopTask;
    private X509Certificate2? _tlsCert;
    private string? _lastCertIpKey;
    private bool _disposed;

    public CompanionServer(
        ICompanionServerHandler handler,
        ISecretProtector protector,
        INetworkDiscoveryService networkDiscovery,
        string? certStoragePath,
        ILogger logger)
    {
        _handler = handler;
        _protector = protector;
        _networkDiscovery = networkDiscovery;
        _certStoragePath = certStoragePath;
        _logger = logger;
    }

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };

    public int ListenPort { get; private set; }

    public bool IsTlsReady => _tlsCert is not null;

    public async Task StartAsync(int preferredPort, CancellationToken cancellationToken = default)
    {
        await _lifecycleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || IsRunning)
            {
                return;
            }

            EnsureCertificateForCurrentNetworkLocked();

            IPAddress bindAddress = IPAddress.Any;
            TcpListener listener = new(bindAddress, preferredPort);
            try
            {
                listener.Start();
            }
            catch (SocketException) when (preferredPort != 0)
            {
                listener.Dispose();
                listener = new TcpListener(bindAddress, 0);
                listener.Start();
            }

            ListenPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _listener = listener;
            _cts = new CancellationTokenSource();
            CancellationToken loopToken = _cts.Token;
            _acceptLoopTask = Task.Run(() => AcceptLoopAsync(listener, loopToken), loopToken);
            LogServerStarted(_logger, ListenPort, IsTlsReady);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycleGate.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopLockedAsync().ConfigureAwait(false);
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public void RefreshCertificateIfNetworkChanged()
    {
        if (!_lifecycleGate.Wait(0))
        {
            return;
        }

        try
        {
            EnsureCertificateForCurrentNetworkLocked();
        }
        finally
        {
            _lifecycleGate.Release();
        }
    }

    public bool IsDeviceConnected(string deviceId) =>
        _sessions.Values.Any(s => string.Equals(s.DeviceId, deviceId, StringComparison.Ordinal));

    public async Task RevokeDeviceSessionsAsync(string deviceId)
    {
        List<ActiveWsSession> matching = [.. _sessions.Values.Where(s => string.Equals(s.DeviceId, deviceId, StringComparison.Ordinal))];
        foreach (ActiveWsSession session in matching)
        {
            _sessions.TryRemove(session.SessionId, out _);
            await session.CloseAsync((WebSocketCloseStatus)4003, "Device revoked").ConfigureAwait(false);
        }
    }

    public async Task BroadcastStateAsync(Func<string, Task<object?>> stateFactory)
    {
        foreach (ActiveWsSession session in _sessions.Values)
        {
            try
            {
                object? payload = await stateFactory(session.DeviceId).ConfigureAwait(false);
                if (payload is not null)
                {
                    await session.SendEncryptedAsync(payload).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogSessionPushFailed(_logger, session.DeviceId, ex);
            }
        }
    }

    public async Task SendToDeviceAsync(string deviceId, object payload)
    {
        foreach (ActiveWsSession session in _sessions.Values.Where(s => string.Equals(s.DeviceId, deviceId, StringComparison.Ordinal)))
        {
            try
            {
                await session.SendEncryptedAsync(payload).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                LogSessionPushFailed(_logger, deviceId, ex);
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _tlsCert?.Dispose();
        _tlsCert = null;
        _lifecycleGate.Dispose();
    }

    private async Task StopLockedAsync()
    {
        CancellationTokenSource? cts = _cts;
        _cts = null;
        if (cts is not null)
        {
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }

        foreach (ActiveWsSession s in _sessions.Values)
        {
            await s.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server stopping").ConfigureAwait(false);
        }

        _sessions.Clear();

        if (_listener is not null)
        {
            try { _listener.Stop(); } catch (SocketException) { }
            _listener.Dispose();
            _listener = null;
        }

        if (_acceptLoopTask is not null)
        {
            try
            {
                await _acceptLoopTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
            }
            catch
            {
            }

            _acceptLoopTask = null;
        }

        cts?.Dispose();
        ListenPort = 0;
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using TcpClient ownedClient = client;
        client.NoDelay = true;
        string? remoteEp = client.Client.RemoteEndPoint?.ToString();
        Stream rawStream = client.GetStream();
        Stream transportStream = rawStream;

        try
        {
            PeekableStream peekStream = new(rawStream);
            using CancellationTokenSource peekCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            peekCts.CancelAfter(TimeSpan.FromSeconds(5));

            int firstByte = await peekStream.PeekFirstByteAsync(peekCts.Token).ConfigureAwait(false);
            if (firstByte < 0)
            {
                return;
            }

            if (firstByte == 0x16 && _tlsCert is not null)
            {
                SslStream ssl = new(peekStream, leaveInnerStreamOpen: false);
                transportStream = ssl;
                await ssl.AuthenticateAsServerAsync(
                    new SslServerAuthenticationOptions
                    {
                        ServerCertificate = _tlsCert,
                        ClientCertificateRequired = false,
                        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                    },
                    peekCts.Token).ConfigureAwait(false);
            }
            else
            {
                transportStream = peekStream;
            }

            HttpRequestHead? head = await ReadHttpRequestHeadAsync(transportStream, cancellationToken).ConfigureAwait(false);
            if (head is null)
            {
                return;
            }

            if (string.Equals(head.Path, "/ws", StringComparison.OrdinalIgnoreCase) &&
                head.Headers.TryGetValue("Upgrade", out string? upgrade) &&
                upgrade.Contains("websocket", StringComparison.OrdinalIgnoreCase) &&
                head.Headers.TryGetValue("Sec-WebSocket-Key", out string? wsKey) &&
                !string.IsNullOrWhiteSpace(wsKey))
            {
                await HandleWebSocketUpgradeAsync(transportStream, wsKey.Trim(), remoteEp, cancellationToken).ConfigureAwait(false);
                return;
            }

            await RouteHttpRequestAsync(transportStream, head, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or AuthenticationException or OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogRequestHandlingFailed(_logger, ex);
        }
        finally
        {
            await transportStream.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task RouteHttpRequestAsync(Stream stream, HttpRequestHead head, CancellationToken cancellationToken)
    {
        if (string.Equals(head.Method, "GET", StringComparison.OrdinalIgnoreCase))
        {
            if (string.Equals(head.Path, "/api/pair/info", StringComparison.OrdinalIgnoreCase))
            {
                (int status, object body) = await _handler.HandlePairInfoAsync(cancellationToken).ConfigureAwait(false);
                await WriteJsonResponseAsync(stream, status, body, cancellationToken).ConfigureAwait(false);
                return;
            }

            string assetName = head.Path switch
            {
                "/" or "/index.html" => "index.html",
                "/styles.css" => "styles.css",
                "/app.js" => "app.js",
                "/crypto.js" => "crypto.js",
                "/manifest.webmanifest" => "manifest.webmanifest",
                "/sw.js" => "sw.js",
                "/icon.svg" => "icon.svg",
                _ => string.Empty,
            };

            if (!string.IsNullOrEmpty(assetName) && TryReadCompanionAsset(assetName, out byte[]? bytes, out string? contentType))
            {
                await WriteHttpResponseAsync(stream, 200, "OK", contentType!, bytes!, "no-cache", cancellationToken).ConfigureAwait(false);
                return;
            }
        }
        else if (string.Equals(head.Method, "POST", StringComparison.OrdinalIgnoreCase) &&
                 string.Equals(head.Path, "/api/pair", StringComparison.OrdinalIgnoreCase))
        {
            byte[]? bodyBytes = await ReadHttpBodyAsync(stream, head, MaxPairBodyBytes, cancellationToken).ConfigureAwait(false);
            if (bodyBytes is null || bodyBytes.Length == 0)
            {
                await WriteJsonResponseAsync(stream, 400, new ErrorResponseDto("Invalid or oversized pairing request body."), cancellationToken).ConfigureAwait(false);
                return;
            }

            PairRequestDto? pairReq;
            try
            {
                pairReq = JsonSerializer.Deserialize(bodyBytes, PhoneDeckJsonContext.Default.PairRequestDto);
            }
            catch (JsonException)
            {
                pairReq = null;
            }

            if (pairReq is null)
            {
                await WriteJsonResponseAsync(stream, 400, new ErrorResponseDto("Malformed pairing JSON."), cancellationToken).ConfigureAwait(false);
                return;
            }

            (int status, object body) = await _handler.HandlePairExchangeAsync(pairReq, cancellationToken).ConfigureAwait(false);
            await WriteJsonResponseAsync(stream, status, body, cancellationToken).ConfigureAwait(false);
            return;
        }

        await WriteJsonResponseAsync(stream, 404, new ErrorResponseDto("Not found."), cancellationToken).ConfigureAwait(false);
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Security",
        "CA5350:Do Not Use Weak Cryptographic Algorithms",
        Justification = "RFC 6455 Sec-WebSocket-Accept explicitly requires SHA-1; channel encryption uses TLS and AES-256-GCM.")]
    private async Task HandleWebSocketUpgradeAsync(
        Stream stream,
        string secWebSocketKey,
        string? remoteEndpoint,
        CancellationToken cancellationToken)
    {
        byte[] acceptHash = SHA1.HashData(Encoding.ASCII.GetBytes(secWebSocketKey + WebSocketMagicGuid));
        string acceptHeader = Convert.ToBase64String(acceptHash);

        string responseHead =
            "HTTP/1.1 101 Switching Protocols\r\n" +
            "Upgrade: websocket\r\n" +
            "Connection: Upgrade\r\n" +
            $"Sec-WebSocket-Accept: {acceptHeader}\r\n\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(responseHead), cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);

        using WebSocket ws = WebSocket.CreateFromStream(
            stream,
            new WebSocketCreationOptions
            {
                IsServer = true,
                KeepAliveInterval = TimeSpan.FromSeconds(20),
            });

        byte[] serverNonce = CompanionSessionCrypto.GenerateRandomBytes(32);
        (byte[] serverPriv, byte[] serverPub) = CompanionSessionCrypto.GenerateX25519KeyPair();

        WsHelloDto hello = new("hello", Convert.ToBase64String(serverNonce), Convert.ToBase64String(serverPub));
        byte[] helloBytes = JsonSerializer.SerializeToUtf8Bytes(hello, PhoneDeckJsonContext.Default.WsHelloDto);
        await ws.SendAsync(helloBytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);

        using CancellationTokenSource authTimeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        authTimeout.CancelAfter(TimeSpan.FromSeconds(10));

        string? authJson = await ReadTextMessageAsync(ws, MaxPairBodyBytes, authTimeout.Token).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(authJson))
        {
            await SafeCloseWsAsync(ws, (WebSocketCloseStatus)4001, "Authentication timeout").ConfigureAwait(false);
            return;
        }

        WsClientAuthDto? authMsg;
        try
        {
            authMsg = JsonSerializer.Deserialize(authJson, PhoneDeckJsonContext.Default.WsClientAuthDto);
        }
        catch (JsonException)
        {
            authMsg = null;
        }

        if (authMsg is null ||
            !string.Equals(authMsg.T, "auth", StringComparison.Ordinal) ||
            string.IsNullOrWhiteSpace(authMsg.DeviceId) ||
            string.IsNullOrWhiteSpace(authMsg.ClientNonce) ||
            string.IsNullOrWhiteSpace(authMsg.ClientEphemeralPub) ||
            string.IsNullOrWhiteSpace(authMsg.Mac))
        {
            await SafeCloseWsAsync(ws, (WebSocketCloseStatus)4001, "Invalid auth frame").ConfigureAwait(false);
            return;
        }

        byte[] clientNonce;
        byte[] clientPub;
        byte[] candidateMac;
        try
        {
            clientNonce = Convert.FromBase64String(authMsg.ClientNonce);
            clientPub = Convert.FromBase64String(authMsg.ClientEphemeralPub);
            candidateMac = Convert.FromBase64String(authMsg.Mac);
        }
        catch (FormatException)
        {
            await SafeCloseWsAsync(ws, (WebSocketCloseStatus)4001, "Malformed auth credentials").ConfigureAwait(false);
            return;
        }

        if (clientNonce.Length != 32 || clientPub.Length != 32 || candidateMac.Length != 32)
        {
            await SafeCloseWsAsync(ws, (WebSocketCloseStatus)4001, "Invalid auth key length").ConfigureAwait(false);
            return;
        }

        (AuthenticatedDeviceContext? device, WsAuthResultDto? initialState, bool isRevoked) =
            await _handler.AuthenticateSessionAsync(
                authMsg.DeviceId.Trim(),
                serverNonce,
                clientNonce,
                clientPub,
                serverPub,
                candidateMac,
                remoteEndpoint,
                cancellationToken).ConfigureAwait(false);

        if (device is null || initialState is null)
        {
            WsAuthResultDto fail = new(isRevoked ? "revoked" : "auth.fail", isRevoked ? "Device authorization revoked." : "Invalid device credentials.", null, null, 0, false, null);
            byte[] failBytes = JsonSerializer.SerializeToUtf8Bytes(fail, PhoneDeckJsonContext.Default.WsAuthResultDto);
            await ws.SendAsync(failBytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
            await SafeCloseWsAsync(ws, (WebSocketCloseStatus)(isRevoked ? 4003 : 4001), fail.Message ?? "Unauthorized").ConfigureAwait(false);
            return;
        }

        byte[] shared = CompanionSessionCrypto.ComputeX25519SharedSecret(serverPriv, clientPub);
        if (CompanionSessionCrypto.IsAllZero(shared))
        {
            await SafeCloseWsAsync(ws, (WebSocketCloseStatus)4001, "Weak peer ephemeral key").ConfigureAwait(false);
            return;
        }

        byte[] sessionKey = CompanionSessionCrypto.DeriveSessionKey(shared, device.DeviceSecret, serverNonce, clientNonce);
        CryptographicOperations.ZeroMemory(shared);

        string sessionId = Guid.NewGuid().ToString("N");
        ActiveWsSession session = new(sessionId, device.DeviceId, ws, sessionKey);
        _sessions[sessionId] = session;

        try
        {
            byte[] okBytes = JsonSerializer.SerializeToUtf8Bytes(initialState, PhoneDeckJsonContext.Default.WsAuthResultDto);
            await session.SendRawTextAsync(okBytes, cancellationToken).ConfigureAwait(false);

            while (ws.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
            {
                string? frameJson = await ReadTextMessageAsync(ws, MaxWsFrameBytes, cancellationToken).ConfigureAwait(false);
                if (frameJson is null)
                {
                    break;
                }

                WsEncryptedEnvelopeDto? env;
                try
                {
                    env = JsonSerializer.Deserialize(frameJson, PhoneDeckJsonContext.Default.WsEncryptedEnvelopeDto);
                }
                catch (JsonException)
                {
                    break;
                }

                if (env is null || string.IsNullOrWhiteSpace(env.Ct) || !session.AcceptSequence(env.Seq))
                {
                    await SafeCloseWsAsync(ws, WebSocketCloseStatus.PolicyViolation, "Invalid or replayed sequence").ConfigureAwait(false);
                    break;
                }

                byte[] plainBytes;
                try
                {
                    byte[] ctBytes = Convert.FromBase64String(env.Ct);
                    plainBytes = CompanionSessionCrypto.DecryptFrame(sessionKey, "C2S", env.Seq, device.DeviceId, ctBytes);
                }
                catch (Exception ex) when (ex is CryptographicException or FormatException)
                {
                    await SafeCloseWsAsync(ws, WebSocketCloseStatus.PolicyViolation, "AEAD verification failed").ConfigureAwait(false);
                    break;
                }

                WsClientCommandDto? cmd;
                try
                {
                    cmd = JsonSerializer.Deserialize(plainBytes, PhoneDeckJsonContext.Default.WsClientCommandDto);
                }
                catch (JsonException)
                {
                    cmd = null;
                }

                if (cmd is not null)
                {
                    await _handler.HandleClientCommandAsync(
                        device.DeviceId,
                        cmd,
                        session.SendEncryptedAsync,
                        cancellationToken).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _sessions.TryRemove(sessionId, out _);
            session.Dispose();
            bool anyRemaining = _sessions.Values.Any(s => string.Equals(s.DeviceId, device.DeviceId, StringComparison.Ordinal));
            await _handler.OnSessionDisconnectedAsync(device.DeviceId, anyRemaining).ConfigureAwait(false);
        }
    }

    private static async Task<string?> ReadTextMessageAsync(WebSocket ws, int maxBytes, CancellationToken cancellationToken)
    {
        byte[] buffer = new byte[Math.Min(16 * 1024, maxBytes)];
        using MemoryStream ms = new();

        while (true)
        {
            WebSocketReceiveResult result = await ws.ReceiveAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return null;
            }

            if (result.MessageType != WebSocketMessageType.Text)
            {
                return null;
            }

            if (ms.Length + result.Count > maxBytes)
            {
                return null;
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.ToArray());
            }
        }
    }

    private static async Task SafeCloseWsAsync(WebSocket ws, WebSocketCloseStatus status, string reason)
    {
        try
        {
            if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(1));
                await ws.CloseAsync(status, reason, cts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
        }
    }

    private static async Task<HttpRequestHead?> ReadHttpRequestHeadAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] buf = new byte[MaxHeaderBytes];
        int filled = 0;
        int headerEnd = -1;

        while (filled < MaxHeaderBytes)
        {
            int n = await stream.ReadAsync(buf.AsMemory(filled, MaxHeaderBytes - filled), cancellationToken).ConfigureAwait(false);
            if (n == 0)
            {
                return null;
            }

            filled += n;
            headerEnd = FindHeaderEnd(buf.AsSpan(0, filled));
            if (headerEnd >= 0)
            {
                break;
            }
        }

        if (headerEnd < 0)
        {
            return null;
        }

        string headerText = Encoding.ASCII.GetString(buf, 0, headerEnd);
        string[] lines = headerText.Split("\r\n", StringSplitOptions.None);
        if (lines.Length == 0)
        {
            return null;
        }

        string[] parts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        string method = parts[0];
        string rawTarget = parts[1];
        int qIdx = rawTarget.IndexOf('?', StringComparison.Ordinal);
        string path = qIdx >= 0 ? rawTarget[..qIdx] : rawTarget;

        Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':', StringComparison.Ordinal);
            if (colon > 0)
            {
                string key = lines[i][..colon].Trim();
                string value = lines[i][(colon + 1)..].Trim();
                headers[key] = value;
            }
        }

        int bodyStart = headerEnd + 4;
        byte[] bodyPrefix = filled > bodyStart ? buf.AsSpan(bodyStart, filled - bodyStart).ToArray() : [];
        return new HttpRequestHead(method, path, headers, bodyPrefix);
    }

    private static int FindHeaderEnd(ReadOnlySpan<byte> span)
    {
        for (int i = 0; i <= span.Length - 4; i++)
        {
            if (span[i] == '\r' && span[i + 1] == '\n' && span[i + 2] == '\r' && span[i + 3] == '\n')
            {
                return i;
            }
        }

        return -1;
    }

    private static async Task<byte[]?> ReadHttpBodyAsync(Stream stream, HttpRequestHead head, int maxBytes, CancellationToken cancellationToken)
    {
        if (head.Headers.TryGetValue("Transfer-Encoding", out string? te) &&
            te.Contains("chunked", StringComparison.OrdinalIgnoreCase))
        {
            return await ReadChunkedBodyAsync(stream, head.BodyPrefix, maxBytes, cancellationToken).ConfigureAwait(false);
        }

        if (!head.Headers.TryGetValue("Content-Length", out string? lenHeader) ||
            !int.TryParse(lenHeader, NumberStyles.Integer, CultureInfo.InvariantCulture, out int contentLength) ||
            contentLength <= 0 ||
            contentLength > maxBytes)
        {
            return null;
        }

        byte[] bodyBytes = new byte[contentLength];
        int initial = Math.Min(head.BodyPrefix.Length, contentLength);
        head.BodyPrefix.AsSpan(0, initial).CopyTo(bodyBytes);
        int totalRead = initial;
        while (totalRead < contentLength)
        {
            int read = await stream.ReadAsync(bodyBytes.AsMemory(totalRead, contentLength - totalRead), cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return null;
            }

            totalRead += read;
        }

        return bodyBytes;
    }

    private static async Task<byte[]?> ReadChunkedBodyAsync(Stream stream, byte[] prefix, int maxBytes, CancellationToken cancellationToken)
    {
        using MemoryStream output = new();
        int prefixOffset = 0;

        async Task<int> ReadOneByteAsync()
        {
            if (prefixOffset < prefix.Length)
            {
                return prefix[prefixOffset++];
            }

            byte[] b = new byte[1];
            int n = await stream.ReadAsync(b.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            return n == 0 ? -1 : b[0];
        }

        async Task<string?> ReadLineAsync()
        {
            List<byte> line = [];
            while (line.Count < 128)
            {
                int ch = await ReadOneByteAsync().ConfigureAwait(false);
                if (ch < 0)
                {
                    return null;
                }

                if (ch == '\r')
                {
                    int next = await ReadOneByteAsync().ConfigureAwait(false);
                    if (next == '\n')
                    {
                        return Encoding.ASCII.GetString([.. line]);
                    }

                    return null;
                }

                line.Add((byte)ch);
            }

            return null;
        }

        while (true)
        {
            string? sizeLine = await ReadLineAsync().ConfigureAwait(false);
            if (sizeLine is null)
            {
                return null;
            }

            int semi = sizeLine.IndexOf(';', StringComparison.Ordinal);
            string hexLen = (semi >= 0 ? sizeLine[..semi] : sizeLine).Trim();
            if (!int.TryParse(hexLen, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int chunkLen) || chunkLen < 0)
            {
                return null;
            }

            if (chunkLen == 0)
            {
                _ = await ReadLineAsync().ConfigureAwait(false);
                return output.ToArray();
            }

            if (output.Length + chunkLen > maxBytes)
            {
                return null;
            }

            for (int i = 0; i < chunkLen; i++)
            {
                int b = await ReadOneByteAsync().ConfigureAwait(false);
                if (b < 0)
                {
                    return null;
                }

                output.WriteByte((byte)b);
            }

            // Consume trailing CRLF after chunk payload
            _ = await ReadLineAsync().ConfigureAwait(false);
        }
    }

    private static Task WriteJsonResponseAsync(Stream stream, int statusCode, object body, CancellationToken cancellationToken)
    {
        byte[] jsonBytes = body switch
        {
            PairInfoResponseDto dto => JsonSerializer.SerializeToUtf8Bytes(dto, PhoneDeckJsonContext.Default.PairInfoResponseDto),
            PairResponseDto dto => JsonSerializer.SerializeToUtf8Bytes(dto, PhoneDeckJsonContext.Default.PairResponseDto),
            ErrorResponseDto dto => JsonSerializer.SerializeToUtf8Bytes(dto, PhoneDeckJsonContext.Default.ErrorResponseDto),
            _ => "{}"u8.ToArray(),
        };

        string reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            403 => "Forbidden",
            404 => "Not Found",
            429 => "Too Many Requests",
            _ => "OK",
        };

        return WriteHttpResponseAsync(stream, statusCode, reason, "application/json; charset=utf-8", jsonBytes, "no-store", cancellationToken);
    }

    private static async Task WriteHttpResponseAsync(
        Stream stream,
        int statusCode,
        string reasonPhrase,
        string contentType,
        byte[] body,
        string cacheControl,
        CancellationToken cancellationToken)
    {
        string head =
            $"HTTP/1.1 {statusCode} {reasonPhrase}\r\n" +
            $"Content-Type: {contentType}\r\n" +
            $"Content-Length: {body.Length}\r\n" +
            $"Cache-Control: {cacheControl}\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Connection: close\r\n\r\n";

        byte[] headBytes = Encoding.ASCII.GetBytes(head);
        await stream.WriteAsync(headBytes, cancellationToken).ConfigureAwait(false);
        if (body.Length > 0)
        {
            await stream.WriteAsync(body, cancellationToken).ConfigureAwait(false);
        }

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool TryReadCompanionAsset(string assetName, out byte[]? content, out string? contentType)
    {
        contentType = assetName switch
        {
            "index.html" => "text/html; charset=utf-8",
            "styles.css" => "text/css; charset=utf-8",
            "app.js" => "application/javascript; charset=utf-8",
            "crypto.js" => "application/javascript; charset=utf-8",
            "sw.js" => "application/javascript; charset=utf-8",
            "manifest.webmanifest" => "application/manifest+json; charset=utf-8",
            "icon.svg" => "image/svg+xml",
            _ => null,
        };

        if (contentType is null)
        {
            content = null;
            return false;
        }

        string suffix = $".{assetName}";
        string? resName = ModulesAssembly
            .GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));

        if (resName is not null)
        {
            using Stream? s = ModulesAssembly.GetManifestResourceStream(resName);
            if (s is not null)
            {
                using MemoryStream ms = new();
                s.CopyTo(ms);
                content = ms.ToArray();
                return true;
            }
        }

        content = null;
        return false;
    }

    private void EnsureCertificateForCurrentNetworkLocked()
    {
        IReadOnlyList<string> ips = _networkDiscovery.GetActiveLanIPv4Addresses();
        string ipKey = string.Join(',', ips);
        if (_tlsCert is not null && string.Equals(_lastCertIpKey, ipKey, StringComparison.Ordinal))
        {
            return;
        }

        if (_tlsCert is null && _certStoragePath is not null && File.Exists(_certStoragePath))
        {
            try
            {
                byte[] encryptedPfx = File.ReadAllBytes(_certStoragePath);
                byte[] pfxBytes = _protector.Unprotect(encryptedPfx, "phone-tls-cert");
                X509Certificate2 loaded = X509CertificateLoader.LoadPkcs12(
                    pfxBytes,
                    null,
                    X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
                CryptographicOperations.ZeroMemory(pfxBytes);

                if (loaded.NotAfter > DateTimeOffset.UtcNow.AddDays(7) &&
                    ips.All(ip => loaded.SubjectName is not null && CertificateHasSan(loaded, ip)))
                {
                    _tlsCert = loaded;
                    _lastCertIpKey = ipKey;
                    return;
                }

                loaded.Dispose();
            }
            catch
            {
            }
        }

        X509Certificate2 created = CreateSelfSignedLanCertificate(ips);
        byte[] exported = created.Export(X509ContentType.Pfx);
        X509Certificate2 schannelReady = X509CertificateLoader.LoadPkcs12(
            exported,
            null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);

        if (_certStoragePath is not null)
        {
            try
            {
                string? dir = Path.GetDirectoryName(_certStoragePath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                File.WriteAllBytes(_certStoragePath, _protector.Protect(exported, "phone-tls-cert"));
            }
            catch
            {
            }
        }

        CryptographicOperations.ZeroMemory(exported);
        created.Dispose();

        _tlsCert?.Dispose();
        _tlsCert = schannelReady;
        _lastCertIpKey = ipKey;
    }

    private static bool CertificateHasSan(X509Certificate2 cert, string ipString)
    {
        foreach (X509Extension ext in cert.Extensions)
        {
            if (ext is X509SubjectAlternativeNameExtension san)
            {
                return san.EnumerateIPAddresses().Any(a => string.Equals(a.ToString(), ipString, StringComparison.Ordinal));
            }
        }

        return false;
    }

    private static X509Certificate2 CreateSelfSignedLanCertificate(IReadOnlyList<string> lanIps)
    {
        using RSA rsa = RSA.Create(2048);
        CertificateRequest req = new(
            "CN=ISLA Phone Companion",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], true));

        SubjectAlternativeNameBuilder san = new();
        san.AddDnsName("localhost");
        san.AddIpAddress(IPAddress.Loopback);
        foreach (string ipStr in lanIps)
        {
            if (IPAddress.TryParse(ipStr, out IPAddress? parsed))
            {
                san.AddIpAddress(parsed);
            }
        }

        req.CertificateExtensions.Add(san.Build());
        return req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(2));
    }

    private sealed record HttpRequestHead(
        string Method,
        string Path,
        Dictionary<string, string> Headers,
        byte[] BodyPrefix);

    private sealed class ActiveWsSession : IDisposable
    {
        private readonly WebSocket _ws;
        private readonly byte[] _sessionKey;
        private readonly SemaphoreSlim _sendGate = new(1, 1);
        private ulong _txSeq;
        private ulong _rxSeq;
        private bool _disposed;

        public ActiveWsSession(string sessionId, string deviceId, WebSocket ws, byte[] sessionKey)
        {
            SessionId = sessionId;
            DeviceId = deviceId;
            _ws = ws;
            _sessionKey = sessionKey;
        }

        public string SessionId { get; }

        public string DeviceId { get; }

        public bool AcceptSequence(ulong candidate)
        {
            if (candidate <= _rxSeq)
            {
                return false;
            }

            _rxSeq = candidate;
            return true;
        }

        public async Task SendRawTextAsync(byte[] utf8Json, CancellationToken cancellationToken)
        {
            await _sendGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_ws.State == WebSocketState.Open)
                {
                    await _ws.SendAsync(utf8Json, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                _sendGate.Release();
            }
        }

        public async Task SendEncryptedAsync(object payload)
        {
            if (_disposed || _ws.State != WebSocketState.Open)
            {
                return;
            }

            byte[] plainBytes = payload switch
            {
                WsStatePushDto dto => JsonSerializer.SerializeToUtf8Bytes(dto, PhoneDeckJsonContext.Default.WsStatePushDto),
                WsTransferStatusDto dto => JsonSerializer.SerializeToUtf8Bytes(dto, PhoneDeckJsonContext.Default.WsTransferStatusDto),
                WsErrorDto dto => JsonSerializer.SerializeToUtf8Bytes(dto, PhoneDeckJsonContext.Default.WsErrorDto),
                _ => "{}"u8.ToArray(),
            };

            await _sendGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_disposed || _ws.State != WebSocketState.Open)
                {
                    return;
                }

                ulong seq = ++_txSeq;
                byte[] sealedBytes = CompanionSessionCrypto.EncryptFrame(_sessionKey, "S2C", seq, DeviceId, plainBytes);
                WsEncryptedEnvelopeDto env = new(seq, Convert.ToBase64String(sealedBytes));
                byte[] frameBytes = JsonSerializer.SerializeToUtf8Bytes(env, PhoneDeckJsonContext.Default.WsEncryptedEnvelopeDto);
                await _ws.SendAsync(frameBytes, WebSocketMessageType.Text, endOfMessage: true, CancellationToken.None).ConfigureAwait(false);
            }
            finally
            {
                _sendGate.Release();
            }
        }

        public async Task CloseAsync(WebSocketCloseStatus status, string reason)
        {
            if (_disposed)
            {
                return;
            }

            await SafeCloseWsAsync(_ws, status, reason).ConfigureAwait(false);
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            CryptographicOperations.ZeroMemory(_sessionKey);
            _sendGate.Dispose();
        }
    }

    private sealed class PeekableStream(Stream inner) : Stream
    {
        private int _peekedByte = -2;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public async ValueTask<int> PeekFirstByteAsync(CancellationToken cancellationToken)
        {
            if (_peekedByte != -2)
            {
                return _peekedByte;
            }

            byte[] b = new byte[1];
            int n = await inner.ReadAsync(b.AsMemory(0, 1), cancellationToken).ConfigureAwait(false);
            _peekedByte = n == 0 ? -1 : b[0];
            return _peekedByte;
        }

        public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count).GetAwaiter().GetResult();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.IsEmpty)
            {
                return 0;
            }

            if (_peekedByte >= 0)
            {
                buffer.Span[0] = (byte)_peekedByte;
                _peekedByte = -1;
                if (buffer.Length == 1)
                {
                    return 1;
                }

                int rest = await inner.ReadAsync(buffer[1..], cancellationToken).ConfigureAwait(false);
                return 1 + rest;
            }

            return await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(buffer, cancellationToken);

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            inner.WriteAsync(buffer, offset, count, cancellationToken);

        public override void Flush() => inner.Flush();

        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    [LoggerMessage(EventId = 5901, Level = LogLevel.Information, Message = "Companion server started on port {Port} (TLS ready: {TlsReady}).")]
    private static partial void LogServerStarted(ILogger logger, int port, bool tlsReady);

    [LoggerMessage(EventId = 5902, Level = LogLevel.Warning, Message = "Failed pushing live companion update to device '{DeviceId}'.")]
    private static partial void LogSessionPushFailed(ILogger logger, string deviceId, Exception exception);

    [LoggerMessage(EventId = 5903, Level = LogLevel.Warning, Message = "Companion server client request failed safely.")]
    private static partial void LogRequestHandlingFailed(ILogger logger, Exception exception);
}
