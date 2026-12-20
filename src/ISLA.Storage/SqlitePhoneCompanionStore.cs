using System.Globalization;
using ISLA.Core.Modules;
using Microsoft.Data.Sqlite;

namespace ISLA.Storage;

/// <summary>
/// SQLite repository backing DPAPI-protected paired phone devices and file transfer records.
/// </summary>
public sealed class SqlitePhoneCompanionStore : IPhoneCompanionStore, IDisposable
{
    private const string EnsureTablesSql = """
        CREATE TABLE IF NOT EXISTS phone_paired_devices (
            device_id TEXT PRIMARY KEY,
            device_name TEXT NOT NULL,
            protected_secret_b64 TEXT NOT NULL,
            allow_media INTEGER NOT NULL,
            allow_input INTEGER NOT NULL,
            allow_files INTEGER NOT NULL,
            created_utc TEXT NOT NULL,
            last_seen_utc TEXT NULL,
            last_remote_endpoint TEXT NULL
        );
        CREATE TABLE IF NOT EXISTS phone_transfer_records (
            transfer_id TEXT PRIMARY KEY,
            device_id TEXT NOT NULL,
            device_name TEXT NOT NULL,
            file_name TEXT NOT NULL,
            byte_size INTEGER NOT NULL,
            bytes_received INTEGER NOT NULL,
            sha256_hex TEXT NOT NULL,
            state TEXT NOT NULL,
            saved_path TEXT NULL,
            status_message TEXT NULL,
            created_utc TEXT NOT NULL
        );
        CREATE INDEX IF NOT EXISTS ix_phone_transfers_created ON phone_transfer_records(created_utc DESC);
        """;

    private readonly StorageOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public SqlitePhoneCompanionStore(StorageOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
    }

    public void Dispose() => _gate.Dispose();

    public async Task<IReadOnlyList<PairedDeviceStoredRecord>> LoadDevicesAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT device_id, device_name, protected_secret_b64, allow_media, allow_input, allow_files,
                       created_utc, last_seen_utc, last_remote_endpoint
                FROM phone_paired_devices
                ORDER BY created_utc DESC;
                """;

            List<PairedDeviceStoredRecord> items = [];
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                items.Add(new PairedDeviceStoredRecord(
                    DeviceId: reader.GetString(0),
                    DeviceName: reader.GetString(1),
                    ProtectedSecretBase64: reader.GetString(2),
                    AllowMedia: reader.GetInt32(3) != 0,
                    AllowInput: reader.GetInt32(4) != 0,
                    AllowFiles: reader.GetInt32(5) != 0,
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    LastSeenUtc: reader.IsDBNull(7)
                        ? null
                        : DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind),
                    LastRemoteEndpoint: reader.IsDBNull(8) ? null : reader.GetString(8)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveDeviceAsync(PairedDeviceStoredRecord device, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(device);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO phone_paired_devices (
                    device_id, device_name, protected_secret_b64, allow_media, allow_input, allow_files,
                    created_utc, last_seen_utc, last_remote_endpoint)
                VALUES (
                    $deviceId, $deviceName, $secret, $allowMedia, $allowInput, $allowFiles,
                    $createdUtc, $lastSeenUtc, $remoteEndpoint)
                ON CONFLICT(device_id) DO UPDATE SET
                    device_name = excluded.device_name,
                    protected_secret_b64 = excluded.protected_secret_b64,
                    allow_media = excluded.allow_media,
                    allow_input = excluded.allow_input,
                    allow_files = excluded.allow_files,
                    last_seen_utc = excluded.last_seen_utc,
                    last_remote_endpoint = excluded.last_remote_endpoint;
                """;
            cmd.Parameters.AddWithValue("$deviceId", device.DeviceId);
            cmd.Parameters.AddWithValue("$deviceName", device.DeviceName);
            cmd.Parameters.AddWithValue("$secret", device.ProtectedSecretBase64);
            cmd.Parameters.AddWithValue("$allowMedia", device.AllowMedia ? 1 : 0);
            cmd.Parameters.AddWithValue("$allowInput", device.AllowInput ? 1 : 0);
            cmd.Parameters.AddWithValue("$allowFiles", device.AllowFiles ? 1 : 0);
            cmd.Parameters.AddWithValue("$createdUtc", device.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$lastSeenUtc", (object?)device.LastSeenUtc?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$remoteEndpoint", (object?)device.LastRemoteEndpoint ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task DeleteDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = "DELETE FROM phone_paired_devices WHERE device_id = $deviceId;";
            cmd.Parameters.AddWithValue("$deviceId", deviceId);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpdateDevicePermissionsAsync(
        string deviceId,
        bool allowMedia,
        bool allowInput,
        bool allowFiles,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE phone_paired_devices
                SET allow_media = $allowMedia,
                    allow_input = $allowInput,
                    allow_files = $allowFiles
                WHERE device_id = $deviceId;
                """;
            cmd.Parameters.AddWithValue("$deviceId", deviceId);
            cmd.Parameters.AddWithValue("$allowMedia", allowMedia ? 1 : 0);
            cmd.Parameters.AddWithValue("$allowInput", allowInput ? 1 : 0);
            cmd.Parameters.AddWithValue("$allowFiles", allowFiles ? 1 : 0);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task UpdateDeviceLastSeenAsync(
        string deviceId,
        DateTimeOffset lastSeenUtc,
        string? remoteEndpoint,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return;
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                UPDATE phone_paired_devices
                SET last_seen_utc = $lastSeenUtc,
                    last_remote_endpoint = $remoteEndpoint
                WHERE device_id = $deviceId;
                """;
            cmd.Parameters.AddWithValue("$deviceId", deviceId);
            cmd.Parameters.AddWithValue("$lastSeenUtc", lastSeenUtc.ToString("O", CultureInfo.InvariantCulture));
            cmd.Parameters.AddWithValue("$remoteEndpoint", (object?)remoteEndpoint ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<CompanionTransferStoredRecord>> LoadTransfersAsync(int limit = 20, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_options.DatabasePath))
            {
                return [];
            }

            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                SELECT transfer_id, device_id, device_name, file_name, byte_size, bytes_received,
                       sha256_hex, state, saved_path, status_message, created_utc
                FROM phone_transfer_records
                ORDER BY created_utc DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 100));

            List<CompanionTransferStoredRecord> items = [];
            await using SqliteDataReader reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                string stateRaw = reader.GetString(7);
                if (!Enum.TryParse(stateRaw, ignoreCase: true, out CompanionTransferState parsedState))
                {
                    parsedState = CompanionTransferState.Failed;
                }

                items.Add(new CompanionTransferStoredRecord(
                    TransferId: reader.GetString(0),
                    DeviceId: reader.GetString(1),
                    DeviceName: reader.GetString(2),
                    FileName: reader.GetString(3),
                    ByteSize: reader.GetInt64(4),
                    BytesReceived: reader.GetInt64(5),
                    Sha256Hex: reader.GetString(6),
                    State: parsedState,
                    SavedPath: reader.IsDBNull(8) ? null : reader.GetString(8),
                    StatusMessage: reader.IsDBNull(9) ? null : reader.GetString(9),
                    CreatedUtc: DateTimeOffset.Parse(reader.GetString(10), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
            }

            return items;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SaveTransferAsync(CompanionTransferStoredRecord transfer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(transfer);

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using SqliteConnection connection = await OpenEnsuredConnectionAsync(cancellationToken).ConfigureAwait(false);
            await using SqliteCommand cmd = connection.CreateCommand();
            cmd.CommandText = """
                INSERT INTO phone_transfer_records (
                    transfer_id, device_id, device_name, file_name, byte_size, bytes_received,
                    sha256_hex, state, saved_path, status_message, created_utc)
                VALUES (
                    $transferId, $deviceId, $deviceName, $fileName, $byteSize, $bytesReceived,
                    $sha256, $state, $savedPath, $statusMsg, $createdUtc)
                ON CONFLICT(transfer_id) DO UPDATE SET
                    bytes_received = excluded.bytes_received,
                    sha256_hex = excluded.sha256_hex,
                    state = excluded.state,
                    saved_path = excluded.saved_path,
                    status_message = excluded.status_message;
                """;
            cmd.Parameters.AddWithValue("$transferId", transfer.TransferId);
            cmd.Parameters.AddWithValue("$deviceId", transfer.DeviceId);
            cmd.Parameters.AddWithValue("$deviceName", transfer.DeviceName);
            cmd.Parameters.AddWithValue("$fileName", transfer.FileName);
            cmd.Parameters.AddWithValue("$byteSize", transfer.ByteSize);
            cmd.Parameters.AddWithValue("$bytesReceived", transfer.BytesReceived);
            cmd.Parameters.AddWithValue("$sha256", transfer.Sha256Hex);
            cmd.Parameters.AddWithValue("$state", transfer.State.ToString());
            cmd.Parameters.AddWithValue("$savedPath", (object?)transfer.SavedPath ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$statusMsg", (object?)transfer.StatusMessage ?? DBNull.Value);
            cmd.Parameters.AddWithValue("$createdUtc", transfer.CreatedUtc.ToString("O", CultureInfo.InvariantCulture));
            await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<SqliteConnection> OpenEnsuredConnectionAsync(CancellationToken cancellationToken)
    {
        string? directory = Path.GetDirectoryName(_options.DatabasePath);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        SqliteConnection connection = new($"Data Source={_options.DatabasePath}");
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

        await using SqliteCommand ensureCmd = connection.CreateCommand();
        ensureCmd.CommandText = EnsureTablesSql;
        await ensureCmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }
}
