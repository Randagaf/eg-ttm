using System.Text.Json;
using EgTtm.Trader.Contracts;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Options;

namespace EgTtm.Trader;

/// <summary>Everything the trader knows about one delivery day. Stored as one JSON document per day.</summary>
public sealed class DeliveryDayState
{
    public required DateOnly DeliveryDate { get; init; }
    public required string Status { get; set; }
    public string? StatusReason { get; set; }
    public ForecastDto? Forecast { get; set; }
    public decimal? NetKwh { get; set; }
    public string? PositionType { get; set; }
    public decimal? QuantityKwh { get; set; }

    /// <summary>The platform's view of our position (id, status, type, quantity).</summary>
    public PlatformPositionDto? Platform { get; set; }

    /// <summary>A POST whose outcome is unknown (timeout, 5xx, 429): resent with the same key and body.</summary>
    public PendingSubmission? Pending { get; set; }

    public MarketStateDto? Market { get; set; }
    public SettlementDto? Settlement { get; set; }
    public ErrorDto? LastError { get; set; }
    public required DateTimeOffset CreatedAt { get; init; }
    public required DateTimeOffset UpdatedAt { get; set; }

    public sealed record PendingSubmission(Guid IdempotencyKey, string Type, decimal QuantityKwh);
}

/// <summary>
/// SQLite store of the trader (decision #24: the trader owns its data). One row per delivery day with
/// the current state, and an append-only history of every step (audit trail, threat T16/T19).
/// </summary>
public sealed class TraderStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;

    public TraderStore(IOptions<TraderOptions> options, IHostEnvironment environment)
    {
        var path = Path.IsPathRooted(options.Value.StorePath)
            ? options.Value.StorePath
            : Path.Combine(environment.ContentRootPath, options.Value.StorePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        using var connection = Open();
        Execute(connection, """
            CREATE TABLE IF NOT EXISTS delivery_days (
                delivery_date TEXT PRIMARY KEY,
                status TEXT NOT NULL,
                state TEXT NOT NULL,
                updated_at TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                delivery_date TEXT NOT NULL,
                at TEXT NOT NULL,
                event TEXT NOT NULL,
                detail TEXT NOT NULL);
            CREATE INDEX IF NOT EXISTS history_day ON history (delivery_date, id);
            CREATE TABLE IF NOT EXISTS ait_forecasts (
                delivery_date TEXT PRIMARY KEY,
                state TEXT NOT NULL,
                updated_at TEXT NOT NULL);
            """);
    }

    public bool CanOpen()
    {
        try
        {
            using var connection = Open();
            return true;
        }
        catch (SqliteException)
        {
            return false;
        }
    }

    public DeliveryDayState? Get(DateOnly day)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT state FROM delivery_days WHERE delivery_date = $d";
        command.Parameters.AddWithValue("$d", Key(day));
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<DeliveryDayState>(json, Json) : null;
    }

    public IReadOnlyList<DeliveryDayState> Range(DateOnly from, DateOnly to)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT state FROM delivery_days WHERE delivery_date BETWEEN $f AND $t ORDER BY delivery_date";
        command.Parameters.AddWithValue("$f", Key(from));
        command.Parameters.AddWithValue("$t", Key(to));
        return Read(command);
    }

    /// <summary>Days whose result is not final yet (position at the platform, market not settled).</summary>
    public IReadOnlyList<DeliveryDayState> Unfinished()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT state FROM delivery_days WHERE status IN ($a, $b, $c, $d) ORDER BY delivery_date";
        command.Parameters.AddWithValue("$a", TraderStatus.Submitted);
        command.Parameters.AddWithValue("$b", TraderStatus.Closed);
        command.Parameters.AddWithValue("$c", TraderStatus.MarketFailed);
        command.Parameters.AddWithValue("$d", TraderStatus.PendingSubmission);
        return Read(command);
    }

    /// <summary>Stores the state and appends a history entry in one transaction.</summary>
    public void Save(DeliveryDayState state, string @event, string detail)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var upsert = connection.CreateCommand())
        {
            upsert.Transaction = transaction;
            upsert.CommandText = """
                INSERT INTO delivery_days (delivery_date, status, state, updated_at) VALUES ($d, $s, $j, $u)
                ON CONFLICT(delivery_date) DO UPDATE SET status = $s, state = $j, updated_at = $u
                """;
            upsert.Parameters.AddWithValue("$d", Key(state.DeliveryDate));
            upsert.Parameters.AddWithValue("$s", state.Status);
            upsert.Parameters.AddWithValue("$j", JsonSerializer.Serialize(state, Json));
            upsert.Parameters.AddWithValue("$u", state.UpdatedAt.ToString("O"));
            upsert.ExecuteNonQuery();
        }

        using (var history = connection.CreateCommand())
        {
            history.Transaction = transaction;
            history.CommandText = "INSERT INTO history (delivery_date, at, event, detail) VALUES ($d, $a, $e, $t)";
            history.Parameters.AddWithValue("$d", Key(state.DeliveryDate));
            history.Parameters.AddWithValue("$a", state.UpdatedAt.ToString("O"));
            history.Parameters.AddWithValue("$e", @event);
            history.Parameters.AddWithValue("$t", detail);
            history.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>The AIT job of a delivery day (requestId, status, result once DONE), or null.</summary>
    public AitForecastRecord? GetAitForecast(DateOnly day)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT state FROM ait_forecasts WHERE delivery_date = $d";
        command.Parameters.AddWithValue("$d", Key(day));
        return command.ExecuteScalar() is string json ? JsonSerializer.Deserialize<AitForecastRecord>(json, Json) : null;
    }

    /// <summary>Stores the AIT job of a day; the requestId is stored before the request is sent.</summary>
    public void SaveAitForecast(AitForecastRecord record)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO ait_forecasts (delivery_date, state, updated_at) VALUES ($d, $j, $u)
            ON CONFLICT(delivery_date) DO UPDATE SET state = $j, updated_at = $u
            """;
        command.Parameters.AddWithValue("$d", Key(record.DeliveryDay));
        command.Parameters.AddWithValue("$j", JsonSerializer.Serialize(record, Json));
        command.Parameters.AddWithValue("$u", record.UpdatedAt.ToString("O"));
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<HistoryEntryDto> History(DateOnly day)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT at, event, detail FROM history WHERE delivery_date = $d ORDER BY id";
        command.Parameters.AddWithValue("$d", Key(day));
        using var reader = command.ExecuteReader();
        var entries = new List<HistoryEntryDto>();
        while (reader.Read())
        {
            entries.Add(new HistoryEntryDto(DateTimeOffset.Parse(reader.GetString(0), System.Globalization.CultureInfo.InvariantCulture), reader.GetString(1), reader.GetString(2)));
        }

        return entries;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static List<DeliveryDayState> Read(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var states = new List<DeliveryDayState>();
        while (reader.Read())
        {
            states.Add(JsonSerializer.Deserialize<DeliveryDayState>(reader.GetString(0), Json)!);
        }

        return states;
    }

    private static string Key(DateOnly day) => day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
}
