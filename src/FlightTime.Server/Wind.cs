using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using FlightTime.Core;

namespace FlightTime.Server;

/// <summary>A place rounded to 0.1 degrees. Nothing more exact leaves the server.</summary>
public readonly record struct Cell(double Latitude, double Longitude)
{
    // + 0.0 turns -0.0 into 0.0
    public static Cell Of(GeoPoint place) => new(Math.Round(place.Latitude, 1) + 0.0, Math.Round(place.Longitude, 1) + 0.0);
    public Cell Next(double north, double east) => Of(new(Latitude + north, Longitude + east));
    public override string ToString() => string.Create(CultureInfo.InvariantCulture, $"{Latitude:F1},{Longitude:F1}");
}

public interface IWindSource
{
    /// <param name="lastRun">Run of the last known forecast, counts if the time of the new one is unknown.</param>
    Task<Forecast> Load(Cell cell, double now, double? lastRun, CancellationToken stop);
    /// <summary>Forecast of the past, for a flight during which this program did not run.</summary>
    Task<Forecast> Archive(Cell cell, double from, double to, CancellationToken stop);
}

/// <summary>Wind at flight height: ICON-D2 of the German weather service from Open-Meteo.</summary>
public sealed class OpenMeteo(HttpClient http, IConfiguration configuration) : IWindSource
{
    private static readonly int[] Heights = [80, 120, 180];
    // Wind over the sea and over land differs, so the neighbours count, too
    private static readonly (double North, double East)[] Neighbours = [(0, 0), (0.1, 0), (-0.1, 0), (0, 0.1), (0, -0.1)];
    private readonly string live = configuration["OpenMeteo"] ?? "https://api.open-meteo.com";
    private readonly string archive = configuration["OpenMeteoArchive"] ?? "https://historical-forecast-api.open-meteo.com";

    public async Task<Forecast> Load(Cell cell, double now, double? lastRun, CancellationToken stop)
    {
        var points = await Read($"{live}/v1/forecast", cell, "forecast_hours=48&past_hours=2", stop);
        double run = 0;
        try
        {
            run = (await Get($"{live}/data/dwd_icon_d2/static/meta.json", 5, stop)).Number("last_run_initialisation_time") ?? 0;
        }
        catch (ServiceException)
        {
            // Unknown, see below
        }
        // It must not look younger than it is. Only without any known run the usual delay is assumed
        return new(run > 0 && run <= now ? run : lastRun ?? now - 4 * 3600, points);
    }

    public async Task<Forecast> Archive(Cell cell, double from, double to, CancellationToken stop) =>
        // It is put together from the first hours of every run
        new(from - 3 * 3600, await Read($"{archive}/v1/forecast", cell, $"start_date={Clock.Date(from):yyyy-MM-dd}&end_date={Clock.Date(to):yyyy-MM-dd}", stop));

    private async Task<IReadOnlyList<ForecastPoint>> Read(string address, Cell cell, string period, CancellationToken stop)
    {
        var places = Neighbours.Select(offset => cell.Next(offset.North, offset.East)).ToList();
        string Join(Func<Cell, double> value) => string.Join(',', places.Select(place => value(place).ToString("F1", CultureInfo.InvariantCulture)));
        var fields = string.Join(',', Heights.SelectMany(height => new[] { $"wind_speed_{height}m", $"wind_direction_{height}m" }).Prepend("surface_pressure").Prepend("temperature_2m"));
        var answer = await Get($"{address}?latitude={Join(place => place.Latitude)}&longitude={Join(place => place.Longitude)}&hourly={fields}&models=dwd_icon_d2&wind_speed_unit=ms&timezone=GMT&timeformat=unixtime&{period}", 10, stop);
        var points = new List<ForecastPoint>();
        foreach (var place in answer.ValueKind == JsonValueKind.Array ? answer.EnumerateArray().ToList() : [answer])
        {
            var hourly = place.At("hourly");
            var time = Values(hourly, "time").OfType<double>().ToList();
            if (time.Count == 0) continue;
            points.Add(new(time, Values(hourly, "temperature_2m"), Values(hourly, "surface_pressure"),
                Values(hourly, "wind_speed_80m"), Values(hourly, "wind_direction_80m"), Values(hourly, "wind_speed_120m"), Values(hourly, "wind_direction_120m"),
                Values(hourly, "wind_speed_180m"), Values(hourly, "wind_direction_180m")));
        }
        if (points.Count == 0 || points[0].Speed80.All(speed => speed is null)) throw new ServiceException("Open-Meteo liefert keinen Wind", 422);
        return points;
    }

    private static List<double?> Values(JsonElement hourly, string name) =>
        hourly.List(name).Select(value => value.ValueKind == JsonValueKind.Number ? value.GetDouble() : (double?)null).ToList();

    private async Task<JsonElement> Get(string address, int seconds, CancellationToken stop)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try
        {
            using var response = await http.GetAsync(address, limit.Token);
            if (!response.IsSuccessStatusCode) throw new ServiceException($"Open-Meteo antwortet mit HTTP {(int)response.StatusCode}", (int)response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException || (error is OperationCanceledException && !stop.IsCancellationRequested))
        {
            throw new ServiceException("Open-Meteo antwortet nicht");
        }
    }
}

public sealed record KnownForecast(long Id, Cell Cell, Forecast Forecast, double LoadedAt)
{
    /// <summary>For this place or directly beside it.</summary>
    public bool IsNear(GeoPoint place)
    {
        var cell = Cell.Of(place);
        return Math.Abs(cell.Latitude - Cell.Latitude) < 0.15 && Math.Abs(cell.Longitude - Cell.Longitude) < 0.15;
    }
}

/// <summary>Keeps the forecasts up to date for all places where somebody needs them.</summary>
public sealed class WindService(IWindSource source, Database database, Clock clock, IHostApplicationLifetime application, ILogger<WindService> log)
{
    private const double Fresh = 900;
    private const double Retry = 60;
    private const double Keep = 30 * 86400;

    private sealed class Entry
    {
        public KnownForecast? Value;
        public double NextTry;
        public Task Loading = Task.CompletedTask;
    }

    private readonly ConcurrentDictionary<Cell, Entry> cells = new();
    private readonly ConcurrentDictionary<string, long> shown = new();
    private readonly ConcurrentDictionary<string, string> conditions = new();

    private Entry At(Cell cell) => cells.GetOrAdd(cell, _ => new()
    {
        // After a restart without a connection the last one still counts, with its real age
        Value = database.First("SELECT id, value, loaded_at FROM forecast WHERE cell = @0 ORDER BY run DESC LIMIT 1",
            row => new KnownForecast(row.GetInt64(0), cell, Json.Read<Forecast>(row.GetString(1))!, row.GetDouble(2)), cell.ToString())
    });

    /// <summary>
    /// Newest known forecast, a new one is loaded in the background. If it can not be loaded, the newest one of the direct
    /// neighbourhood counts: a drone that flies into the next cell must not lose the strong wind.
    /// </summary>
    public KnownForecast? For(GeoPoint place)
    {
        var cell = Cell.Of(place);
        var entry = At(cell);
        var now = clock.Now;
        lock (entry)
        {
            // A time in the future was noted with a wrong clock
            var isOld = entry.Value is null || now - entry.Value.LoadedAt is > Fresh or < -Retry;
            if (isOld && Clock.Steady >= entry.NextTry && entry.Loading.IsCompleted)
            {
                entry.NextTry = Clock.Steady + Retry;
                entry.Loading = Task.Run(() => Load(cell, entry));
            }
        }
        var best = entry.Value;
        if (best is not null && now - best.LoadedAt is < 2 * Fresh and > -Retry) return best;
        foreach (var north in new[] { -0.1, 0, 0.1 })
        foreach (var east in new[] { -0.1, 0, 0.1 })
            if (At(cell.Next(north, east)).Value is { } other && (best is null || other.Forecast.Run > best.Forecast.Run)) best = other;
        return best;
    }

    private async Task Load(Cell cell, Entry entry)
    {
        try
        {
            var now = clock.Now;
            var forecast = await source.Load(cell, now, entry.Value?.Forecast.Run, application.ApplicationStopping);
            // The first answer of a run is kept, later ones no longer hold the hours before
            database.Execute("""
                INSERT INTO forecast (cell, run, loaded_at, value) VALUES (@0, @1, @2, @3)
                ON CONFLICT (cell, run) DO UPDATE SET loaded_at = excluded.loaded_at
                """, cell.ToString(), forecast.Run, now, Json.Write(forecast));
            var id = database.First("SELECT id FROM forecast WHERE cell = @0 AND run = @1", row => row.GetInt64(0), cell.ToString(), forecast.Run);
            (entry.Value, entry.NextTry) = (new(id, cell, forecast, now), 0);
            database.Execute("DELETE FROM forecast WHERE loaded_at < @0", now - Keep);
            database.Execute("DELETE FROM shown_forecast WHERE t < @0", now - Keep);
            database.Execute("DELETE FROM shown_conditions WHERE t < @0", now - Keep);
        }
        catch (ServiceException error)
        {
            log.LogWarning("Windvorhersage: {Message}", error.Message);
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
        catch (Exception error)
        {
            log.LogError(error, "Windvorhersage");
        }
    }

    /// <summary>Notes what counted for a flying drone, so that later the calculation is checked with exactly that.</summary>
    public void NoteShown(string device, KnownForecast? forecast)
    {
        var id = forecast?.Id ?? 0;
        if (shown.TryGetValue(device, out var last) && last == id) return;
        shown[device] = id;
        database.Execute("INSERT OR REPLACE INTO shown_forecast (device, t, forecast) VALUES (@0, @1, @2)", device, clock.Now, forecast?.Id);
    }

    /// <summary>The same for the settings: whoever changes them after a flight must not change the result of the check.</summary>
    public void NoteConditions(string device, ShownConditions now)
    {
        var value = Json.Write(now with { From = 0 });
        if (conditions.TryGetValue(device, out var last) && last == value) return;
        conditions[device] = value;
        database.Execute("INSERT INTO shown_conditions (device, t, value) VALUES (@0, @1, @2)", device, now.From, Json.Write(now));
    }

    /// <summary>The drone has landed: the next flight notes everything again.</summary>
    public void ForgetShown(string device)
    {
        shown.TryRemove(device, out _);
        conditions.TryRemove(device, out _);
    }

    /// <summary>Forecasts that were shown during a flight, null if nobody could see any.</summary>
    public IReadOnlyList<ShownForecast>? Shown(string device, double start, double end)
    {
        var list = database.Query("""
            SELECT shown_forecast.t, forecast.value FROM shown_forecast LEFT JOIN forecast ON forecast.id = shown_forecast.forecast
            WHERE device = @0 AND shown_forecast.t > @1 AND shown_forecast.t <= @2 ORDER BY shown_forecast.t
            """, row => new ShownForecast(row.GetDouble(0), Json.Read<Forecast>(row.Text(1))), device, start - 1800, end);
        return list.Count > 0 ? list : null;
    }

    /// <summary>Settings and entries that counted during a flight, null if the program did not run.</summary>
    public FlightConditions? Conditions(string device, double start, double end)
    {
        var list = database.Query("SELECT value FROM shown_conditions WHERE device = @0 AND t > @1 AND t <= @2 ORDER BY t", row => Json.Read<ShownConditions>(row.GetString(0))!, device, start - 1800, end);
        var typed = database.Query("SELECT t, speed FROM typed_wind WHERE device = @0 AND t > @1 AND t <= @2", row => new TypedWind(row.GetDouble(0), row.GetDouble(1)), device, start - TypedWind.CountsFor, end);
        return list.Count > 0 || typed.Count > 0 ? new(list, typed) : null;
    }

    public Task<Forecast> Archive(Cell cell, double start, double end, CancellationToken stop) => source.Archive(cell, start, end, stop);
}

/// <summary>Wind speed read from the controller, m/s.</summary>
public sealed record TypedWind(double Time, double Speed)
{
    public const double CountsFor = 1200; // seconds

    public static Func<double, double?> At(IReadOnlyList<TypedWind> list) =>
        time => list.Where(entry => entry.Time <= time && entry.Time > time - CountsFor).Select(entry => (double?)entry.Speed).Max();
}

/// <summary>What counted for a flying drone from this time on.</summary>
/// <param name="Light">Payload of at most 700 g.</param>
/// <param name="BatteryFactor">Known weakness of the battery.</param>
public sealed record ShownConditions(double From, FlightSettings Settings, bool Light, double BatteryFactor);

public sealed record FlightConditions(IReadOnlyList<ShownConditions> Shown, IReadOnlyList<TypedWind> Typed);

/// <summary>Forecast that counted from this time on, null = none.</summary>
public sealed record ShownForecast(double From, Forecast? Forecast)
{
    public static Func<double, Wind?> Wind(IReadOnlyList<ShownForecast>? list, double returnHeight) =>
        list is not { Count: > 0 } ? _ => null : time => (list.LastOrDefault(entry => entry.From <= time) ?? list[0]).Forecast?.At(time, returnHeight);
}
