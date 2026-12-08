using EgDashboard.Core;
using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace EgTtm.DataCache.Data;

public sealed record CachedEntry<T>(T Value, DateTimeOffset StoredAt);

public sealed record CacheStatistics(bool Enabled, string Path, int Entries, long PayloadBytes, DateTimeOffset? Oldest, DateTimeOffset? Newest);

/// <summary>Persistent store for days that no longer change.</summary>
public interface IDayCache
{
    Task<CachedEntry<T>?> TryGetAsync<T>(string kind, DateOnly day, CancellationToken cancellationToken);

    Task SetAsync<T>(string kind, DateOnly day, T value, CancellationToken cancellationToken);

    Task<int> ClearAsync(CancellationToken cancellationToken);

    Task<CacheStatistics> GetStatisticsAsync(CancellationToken cancellationToken);

    /// <summary>Checks that the store can be used (readiness).</summary>
    Task<bool> IsUsableAsync(CancellationToken cancellationToken);
}

/// <summary>
/// SQLite file with one row per (kind, day): the JSON of the cached value. Rows written with an
/// older <see cref="SchemaVersion"/> or that cannot be read are treated as missing.
/// </summary>
public sealed partial class SqliteDayCache : IDayCache
{
    /// <summary>Increase when the shape of cached values changes; older rows are then ignored.</summary>
    public const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.General);

    private readonly bool _enabled;
    private readonly string _path;
    private readonly string _connectionString;
    private readonly TimeProvider _time;
    private readonly ILogger<SqliteDayCache> _logger;
    private readonly SemaphoreSlim _initLock = new(1, 1);
    private volatile bool _initialized;

    public SqliteDayCache(
        IOptions<DataOptions> options,
        IHostEnvironment environment,
        [FromKeyedServices(DataCacheServiceCollectionExtensions.ClockKey)] TimeProvider time,
        ILogger<SqliteDayCache> logger)
    {
        var settings = options.Value;
        _enabled = settings.CacheEnabled;
        _path = System.IO.Path.GetFullPath(System.IO.Path.Combine(environment.ContentRootPath, settings.CachePath));
        _connectionString = new SqliteConnectionStringBuilder { DataSource = _path, Mode = SqliteOpenMode.ReadWriteCreate }.ToString();
        _time = time;
        _logger = logger;
    }

    public string Path => _path;

    public async Task<CachedEntry<T>?> TryGetAsync<T>(string kind, DateOnly day, CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return null;
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT payload, stored_at, schema FROM day_cache WHERE kind = $kind AND day = $day";
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$day", Key(day));
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            return null;
        }

        if (reader.GetInt32(2) != SchemaVersion)
        {
            return null;
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(reader.GetString(0), Json);
            var storedAt = DateTimeOffset.Parse(reader.GetString(1), CultureInfo.InvariantCulture);
            return value is null ? null : new CachedEntry<T>(value, storedAt);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or NotSupportedException)
        {
            LogUnreadable(_logger, kind, Key(day), ex.GetType().Name);
            return null;
        }
    }

    public async Task SetAsync<T>(string kind, DateOnly day, T value, CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return;
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO day_cache (kind, day, payload, stored_at, schema) VALUES ($kind, $day, $payload, $stored, $schema)
            ON CONFLICT (kind, day) DO UPDATE SET payload = excluded.payload, stored_at = excluded.stored_at, schema = excluded.schema
            """;
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$day", Key(day));
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(value, Json));
        command.Parameters.AddWithValue("$stored", _time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$schema", SchemaVersion);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        LogStored(_logger, kind, Key(day));
    }

    public async Task<int> ClearAsync(CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return 0;
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM day_cache";
        var removed = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        LogCleared(_logger, removed);
        return removed;
    }

    public async Task<CacheStatistics> GetStatisticsAsync(CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return new CacheStatistics(false, _path, 0, 0, null, null);
        }

        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*), COALESCE(SUM(LENGTH(payload)), 0), MIN(stored_at), MAX(stored_at) FROM day_cache";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
        return new CacheStatistics(true, _path, reader.GetInt32(0), reader.GetInt64(1), ReadInstant(reader, 2), ReadInstant(reader, 3));
    }

    public async Task<bool> IsUsableAsync(CancellationToken cancellationToken)
    {
        if (!_enabled)
        {
            return true;
        }

        try
        {
            await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (SqliteException ex)
        {
            LogUnusable(_logger, _path, ex.SqliteErrorCode);
            return false;
        }
        catch (IOException ex)
        {
            LogUnusable(_logger, _path, ex.HResult);
            return false;
        }
        catch (UnauthorizedAccessException ex)
        {
            LogUnusable(_logger, _path, ex.HResult);
            return false;
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        if (!_initialized)
        {
            await InitializeAsync(cancellationToken).ConfigureAwait(false);
        }

        var connection = new SqliteConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        return connection;
    }

    private async Task InitializeAsync(CancellationToken cancellationToken)
    {
        await _initLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized)
            {
                return;
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(_path)!);
            await using var connection = new SqliteConnection(_connectionString);
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var command = connection.CreateCommand();
            command.CommandText = """
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS day_cache (
                    kind TEXT NOT NULL,
                    day TEXT NOT NULL,
                    payload TEXT NOT NULL,
                    stored_at TEXT NOT NULL,
                    schema INTEGER NOT NULL,
                    PRIMARY KEY (kind, day));
                """;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            _initialized = true;
            LogOpened(_logger, _path);
        }
        finally
        {
            _initLock.Release();
        }
    }

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ReadInstant(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : DateTimeOffset.Parse(reader.GetString(ordinal), CultureInfo.InvariantCulture);

    [LoggerMessage(Level = LogLevel.Information, Message = "Day cache opened at {Path}")]
    private static partial void LogOpened(ILogger logger, string path);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Day cache stored {Kind} for {Day}")]
    private static partial void LogStored(ILogger logger, string kind, string day);

    [LoggerMessage(Level = LogLevel.Information, Message = "Day cache cleared, {Removed} entries removed")]
    private static partial void LogCleared(ILogger logger, int removed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Day cache entry {Kind} {Day} unreadable ({ExceptionType}), reading live instead")]
    private static partial void LogUnreadable(ILogger logger, string kind, string day, string exceptionType);

    [LoggerMessage(Level = LogLevel.Error, Message = "Day cache at {Path} not usable (code {Code})")]
    private static partial void LogUnusable(ILogger logger, string path, int code);
}
