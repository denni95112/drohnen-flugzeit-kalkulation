using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;

namespace FlightTime.Server;

/// <summary>Where settings and flights are kept. The folder is all that has to be saved and moved to another computer.</summary>
public sealed record DataFolder(string Path)
{
    public string File(string name) => System.IO.Path.Combine(Path, name);
}

public static class Json
{
    public static readonly JsonSerializerOptions Options = Set(new(JsonSerializerDefaults.Web));

    public static JsonSerializerOptions Set(JsonSerializerOptions options)
    {
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        options.Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping;
        return options;
    }

    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Options);

    public static T? Read<T>(string? json) => string.IsNullOrEmpty(json) ? default : JsonSerializer.Deserialize<T>(json, Options);
}

/// <summary>SQLite file. Values are named @0, @1 and so on in the order they are passed.</summary>
public sealed class Database
{
    private readonly string connection;

    public Database(DataFolder folder)
    {
        Directory.CreateDirectory(folder.Path);
        var file = folder.File("flugzeit.sqlite");
        connection = new SqliteConnectionStringBuilder { DataSource = file, DefaultTimeout = 10 }.ToString();
        Execute("PRAGMA journal_mode = WAL");
        // It holds the key of UAV-BOS
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        foreach (var statement in Schema) Execute(statement);
        // Since 0.2, a file of 0.1 does not have it
        if (Query("SELECT name FROM pragma_table_info('drawn')", row => row.GetString(0)).All(name => name != "hidden")) Execute("ALTER TABLE drawn ADD COLUMN hidden INTEGER NOT NULL DEFAULT 0");
    }

    private static readonly string[] Schema =
    [
        "CREATE TABLE IF NOT EXISTS setting (name TEXT PRIMARY KEY, value TEXT NOT NULL)",
        // Kept flights: metres from the first position, place rounded to 0.1 degrees, forecast known at that time
        """
        CREATE TABLE IF NOT EXISTS recording (id INTEGER PRIMARY KEY AUTOINCREMENT, flightbook TEXT NOT NULL UNIQUE, device TEXT NOT NULL, name TEXT NOT NULL,
            model TEXT NOT NULL, started_at REAL NOT NULL, ended_at REAL NOT NULL, latitude REAL, longitude REAL, samples TEXT NOT NULL, wind TEXT, wind_source TEXT, conditions TEXT)
        """,
        "CREATE TABLE IF NOT EXISTS result (recording INTEGER NOT NULL, part INTEGER NOT NULL, version TEXT NOT NULL, summary TEXT, PRIMARY KEY (recording, part, version))",
        "CREATE TABLE IF NOT EXISTS part_battery (recording INTEGER NOT NULL, part INTEGER NOT NULL, battery INTEGER NOT NULL, PRIMARY KEY (recording, part))",
        // serials: found by itself, named: has got its number. cycles: the counter of DJI at the time cycles_on
        "CREATE TABLE IF NOT EXISTS battery (id INTEGER PRIMARY KEY AUTOINCREMENT, type TEXT NOT NULL, label TEXT NOT NULL, serials TEXT UNIQUE, named INTEGER NOT NULL DEFAULT 1, cycles INTEGER, cycles_on REAL, factor REAL, retired INTEGER NOT NULL DEFAULT 0, UNIQUE (type, label))",
        "CREATE TABLE IF NOT EXISTS battery_use (device TEXT NOT NULL, t REAL NOT NULL, battery INTEGER NOT NULL, PRIMARY KEY (device, t))",
        "CREATE TABLE IF NOT EXISTS typed_wind (device TEXT NOT NULL, t REAL NOT NULL, speed REAL NOT NULL)",
        // Every forecast that was shown, for the check of the way home. NULL = none was available
        "CREATE TABLE IF NOT EXISTS forecast (id INTEGER PRIMARY KEY AUTOINCREMENT, cell TEXT NOT NULL, run REAL NOT NULL, loaded_at REAL NOT NULL, value TEXT NOT NULL, UNIQUE (cell, run))",
        "CREATE TABLE IF NOT EXISTS shown_forecast (device TEXT NOT NULL, t REAL NOT NULL, forecast INTEGER, PRIMARY KEY (device, t))",
        // The same for settings and battery
        "CREATE TABLE IF NOT EXISTS shown_conditions (device TEXT NOT NULL, t REAL NOT NULL, value TEXT NOT NULL)",
        // Lines drawn into a mission of UAV-BOS, to be able to remove exactly these. The mark is written into the description
        // before the request, element is NULL as long as no answer has come
        "CREATE TABLE IF NOT EXISTS drawn (mark TEXT PRIMARY KEY, element TEXT, device TEXT NOT NULL, mission TEXT NOT NULL, drawn_at REAL NOT NULL)",
        // When the choice of a mission was used the last time
        "CREATE TABLE IF NOT EXISTS zone_used (device TEXT PRIMARY KEY, t REAL NOT NULL)",
        // A way home that used more than calculated. Without a reason the type is locked
        "CREATE TABLE IF NOT EXISTS type_lock (id INTEGER PRIMARY KEY AUTOINCREMENT, type TEXT NOT NULL, recording INTEGER NOT NULL, way_home REAL NOT NULL, excess REAL NOT NULL, locked_at REAL NOT NULL, reason TEXT, unlocked_at REAL)",
    ];

    private T Run<T>(string sql, object?[] values, Func<SqliteCommand, T> run)
    {
        using var open = new SqliteConnection(connection);
        open.Open();
        using var command = open.CreateCommand();
        command.CommandText = sql;
        for (var i = 0; i < values.Length; i++) command.Parameters.AddWithValue($"@{i}", values[i] ?? DBNull.Value);
        return run(command);
    }

    /// <returns>Number of changed rows.</returns>
    public int Execute(string sql, params object?[] values) => Run(sql, values, command => command.ExecuteNonQuery());

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values) => Run(sql, values, command =>
    {
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read()) rows.Add(read(reader));
        return rows;
    });

    public T? First<T>(string sql, Func<SqliteDataReader, T> read, params object?[] values) => Query(sql, read, values).FirstOrDefault();
}

public static class ReaderExtensions
{
    public static double? Number(this SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetDouble(column);
    public static long? Whole(this SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetInt64(column);
    public static string? Text(this SqliteDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
}
