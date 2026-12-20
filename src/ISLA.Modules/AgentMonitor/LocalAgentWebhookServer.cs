using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ISLA.Core.Modules;
using Microsoft.Extensions.Logging;

namespace ISLA.Modules.AgentMonitor;

/// <summary>
/// Loopback-only (127.0.0.1) authenticated local webhook receiver allowing user-authorized local scripts
/// and coding tools to report passive agent status events to ISLA without opening LAN ports.
/// </summary>
internal sealed partial class LocalAgentWebhookServer : IAsyncDisposable
{
    private const int MaxHeaderBytes = 8 * 1024;
    private const int MaxBodyBytes = 16 * 1024;

    private readonly string _bearerToken;
    private readonly Func<byte[], DateTimeOffset, Task<AgentStatusEntry>> _onPayloadReceivedAsync;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private bool _disposed;

    public LocalAgentWebhookServer(
        string bearerToken,
        Func<byte[], DateTimeOffset, Task<AgentStatusEntry>> onPayloadReceivedAsync,
        TimeProvider timeProvider,
        ILogger logger)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(bearerToken);
        _bearerToken = bearerToken;
        _onPayloadReceivedAsync = onPayloadReceivedAsync;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public bool IsRunning => _listener is not null && _cts is { IsCancellationRequested: false };

    public int ListenPort { get; private set; }

    public string EndpointUrl => IsRunning
        ? string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{ListenPort}/agent-status")
        : string.Empty;

    public async Task StartAsync(int preferredPort, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_disposed || IsRunning)
            {
                return;
            }

            // Strictly IPAddress.Loopback so external LAN clients can never reach this script endpoint.
            TcpListener listener = new(IPAddress.Loopback, preferredPort);
            try
            {
                listener.Start();
            }
            catch (SocketException) when (preferredPort != 0)
            {
                listener.Dispose();
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
            }

            ListenPort = ((IPEndPoint)listener.LocalEndpoint).Port;
            _listener = listener;
            _cts = new CancellationTokenSource();
            CancellationToken tok = _cts.Token;
            _acceptTask = Task.Run(() => AcceptLoopAsync(listener, tok), tok);
            LogWebhookStarted(_logger, ListenPort);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            CancellationTokenSource? cts = _cts;
            _cts = null;
            if (cts is not null)
            {
                try { cts.Cancel(); } catch (ObjectDisposedException) { }
            }

            if (_listener is not null)
            {
                try { _listener.Stop(); } catch (SocketException) { }
                _listener.Dispose();
                _listener = null;
            }

            if (_acceptTask is not null)
            {
                try { await _acceptTask.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); } catch { }
                _acceptTask = null;
            }

            cts?.Dispose();
            ListenPort = 0;
        }
        finally
        {
            _gate.Release();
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
        _gate.Dispose();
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
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException or SocketException)
            {
                break;
            }

            _ = Task.Run(() => HandleClientAsync(client, cancellationToken), cancellationToken);
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken cancellationToken)
    {
        using TcpClient owned = client;
        using NetworkStream stream = client.GetStream();

        try
        {
            byte[] buf = new byte[MaxHeaderBytes];
            int filled = 0;
            int headerEnd = -1;
            using CancellationTokenSource readCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            readCts.CancelAfter(TimeSpan.FromSeconds(5));

            while (filled < MaxHeaderBytes)
            {
                int n = await stream.ReadAsync(buf.AsMemory(filled, MaxHeaderBytes - filled), readCts.Token).ConfigureAwait(false);
                if (n == 0)
                {
                    return;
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
                await WriteJsonAsync(stream, 400, new WebhookErrorDto("Header too large."), cancellationToken).ConfigureAwait(false);
                return;
            }

            string headText = Encoding.ASCII.GetString(buf, 0, headerEnd);
            string[] lines = headText.Split("\r\n", StringSplitOptions.None);
            string[] reqParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (reqParts.Length < 2)
            {
                return;
            }

            string method = reqParts[0];
            string path = reqParts[1].Split('?')[0];
            Dictionary<string, string> headers = new(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':', StringComparison.Ordinal);
                if (colon > 0)
                {
                    headers[lines[i][..colon].Trim()] = lines[i][(colon + 1)..].Trim();
                }
            }

            if (!string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(path, "/agent-status", StringComparison.OrdinalIgnoreCase))
            {
                await WriteJsonAsync(stream, 404, new WebhookErrorDto("Not found."), cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!IsAuthorized(headers))
            {
                await WriteJsonAsync(stream, 401, new WebhookErrorDto("Missing or invalid Bearer token."), cancellationToken).ConfigureAwait(false);
                return;
            }

            if (!headers.TryGetValue("Content-Length", out string? lenStr) ||
                !int.TryParse(lenStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out int contentLen) ||
                contentLen <= 0 ||
                contentLen > MaxBodyBytes)
            {
                await WriteJsonAsync(stream, 400, new WebhookErrorDto("Invalid or oversized payload (max 16 KB)."), cancellationToken).ConfigureAwait(false);
                return;
            }

            int bodyStart = headerEnd + 4;
            int prefixLen = Math.Min(filled - bodyStart, contentLen);
            byte[] body = new byte[contentLen];
            if (prefixLen > 0)
            {
                buf.AsSpan(bodyStart, prefixLen).CopyTo(body);
            }

            int offset = prefixLen;
            while (offset < contentLen)
            {
                int r = await stream.ReadAsync(body.AsMemory(offset, contentLen - offset), readCts.Token).ConfigureAwait(false);
                if (r == 0)
                {
                    await WriteJsonAsync(stream, 400, new WebhookErrorDto("Incomplete payload."), cancellationToken).ConfigureAwait(false);
                    return;
                }

                offset += r;
            }

            AgentStatusEntry entry = await _onPayloadReceivedAsync(body, _timeProvider.GetUtcNow()).ConfigureAwait(false);
            if (entry.HealthKind == AgentHealthKind.Malformed)
            {
                await WriteJsonAsync(stream, 400, new WebhookErrorDto(entry.ErrorDetail ?? "Malformed status JSON."), cancellationToken).ConfigureAwait(false);
                return;
            }

            await WriteJsonAsync(
                stream,
                200,
                new WebhookAckDto(true, entry.SourceId, entry.AgentName, entry.RunState.ToString(), entry.HealthKind.ToString()),
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or SocketException or OperationCanceledException or ObjectDisposedException)
        {
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            LogWebhookClientFailed(_logger, ex);
        }
    }

    private bool IsAuthorized(Dictionary<string, string> headers)
    {
        if (!headers.TryGetValue("Authorization", out string? auth) ||
            !auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string presented = auth[7..].Trim();
        byte[] presentedBytes = Encoding.UTF8.GetBytes(presented);
        byte[] expectedBytes = Encoding.UTF8.GetBytes(_bearerToken);
        return presentedBytes.Length == expectedBytes.Length &&
               CryptographicOperations.FixedTimeEquals(presentedBytes, expectedBytes);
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

    private static async Task WriteJsonAsync(Stream stream, int statusCode, object dto, CancellationToken cancellationToken)
    {
        byte[] json = dto switch
        {
            WebhookAckDto ack => JsonSerializer.SerializeToUtf8Bytes(ack, AgentMonitorJsonContext.Default.WebhookAckDto),
            WebhookErrorDto err => JsonSerializer.SerializeToUtf8Bytes(err, AgentMonitorJsonContext.Default.WebhookErrorDto),
            _ => "{}"u8.ToArray(),
        };

        string reason = statusCode switch
        {
            200 => "OK",
            400 => "Bad Request",
            401 => "Unauthorized",
            404 => "Not Found",
            _ => "OK",
        };

        string head =
            $"HTTP/1.1 {statusCode} {reason}\r\n" +
            $"Content-Type: application/json; charset=utf-8\r\n" +
            $"Content-Length: {json.Length}\r\n" +
            "Cache-Control: no-store\r\n" +
            "X-Content-Type-Options: nosniff\r\n" +
            "Connection: close\r\n\r\n";

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(json, cancellationToken).ConfigureAwait(false);
        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    [LoggerMessage(EventId = 6001, Level = LogLevel.Information, Message = "Loopback agent status webhook started on 127.0.0.1:{Port}.")]
    private static partial void LogWebhookStarted(ILogger logger, int port);

    [LoggerMessage(EventId = 6002, Level = LogLevel.Warning, Message = "Loopback agent status request failed cleanly.")]
    private static partial void LogWebhookClientFailed(ILogger logger, Exception exception);
}
