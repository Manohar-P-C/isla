namespace ISLA.Storage;

/// <summary>
/// Configuration for ISLA's local SQLite persistence store.
/// </summary>
public sealed record StorageOptions(string DatabasePath);
