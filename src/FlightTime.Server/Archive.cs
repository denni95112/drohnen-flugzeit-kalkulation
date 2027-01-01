using FlightTime.Core;

namespace FlightTime.Server;

/// <summary>A kept flight. One entry in the flight book can have several parts: a battery change makes a new one.</summary>
public sealed record Recording(long Id, string Device, string Name, string Model, double Start, List<Sample> Samples, IReadOnlyList<ShownForecast>? Wind, string? WindSource, FlightConditions? Conditions)
{
    public Aircraft? Type => Aircraft.ByModel(Model);

    /// <summary>Parts long enough to say something.</summary>
    public List<Flight> Flights() => Telemetry.SplitFlights(Telemetry.Clean(Samples)).Where(flight => flight.Samples.Count > 30).ToList();
}

/// <summary>
/// Work after the landing: fetches finished flights from the flight book of UAV-BOS and compares them with the calculation.
/// UAV-BOS is the recorder, so nothing is missing if this program did not run during a flight.
/// </summary>
public sealed class Archive(IUavBos uavBos, LiveService live, WindService winds, SettingsStore settings, Database database, BatteryBook batteries, Clock clock, Mode mode, ILogger<Archive> log) : BackgroundService
{
    /// <summary>Increase it when the formulas change, then all flights are calculated again.</summary>
    private const string Version = "4";
    private const double LockFrom = 5; // points more than the careful calculation

    private readonly Dictionary<string, double> notBefore = []; // steady clock
    private const double Incomplete = 3 * 3600; // so long the history may still be on its way

    /// <summary>In the demo there is always a drone in the air, and its flights cost nothing.</summary>
    private bool IsQuiet => mode.IsDemo || live.IsQuiet;

    /// <summary>What is just being done, empty if everything is up to date.</summary>
    public string Progress { get; private set; } = "";

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(15), stop);
            while (true)
            {
                try
                {
                    await CatchUp(stop);
                }
                catch (ServiceException error)
                {
                    log.LogWarning("Auswertung: {Message}", error.Message);
                    Progress = $"Flüge konnten nicht geholt werden: {error.Message}.";
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogError(error, "Auswertung");
                    Progress = "Die Auswertung meldet einen Fehler. Einzelheiten stehen im Protokoll des Programms.";
                }
                await Task.Delay(TimeSpan.FromMinutes(IsQuiet ? 10 : 1), stop);
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
    }

    /// <summary>Fetches and calculates whatever is missing, never while a drone flies.</summary>
    internal async Task CatchUp(CancellationToken stop)
    {
        if (!uavBos.IsConfigured || !IsQuiet) return;
        var drones = live.Known.ToDictionary(drone => drone.Id);
        var kept = database.Query("SELECT flightbook FROM recording", row => row.GetString(0)).ToHashSet();
        var open = (await uavBos.FlightBooks(stop))
            .Where(book => drones.ContainsKey(book.Device) && !kept.Contains(book.Id) && book.End < clock.Now - 600)
            .OrderByDescending(book => book.Start).ToList();
        var failed = 0;
        for (var i = 0; i < open.Count && IsQuiet; i++)
        {
            Progress = $"{open.Count - i} Flüge werden noch geholt…";
            // A flight that can not be fetched must not block the others
            if (notBefore.GetValueOrDefault(open[i].Id) > Clock.Steady)
            {
                failed++;
                continue;
            }
            try
            {
                await Keep(open[i], drones[open[i].Device], stop);
            }
            catch (ServiceException error)
            {
                failed++;
                notBefore[open[i].Id] = Clock.Steady + 1800;
                log.LogWarning("Flug aus dem Flugbuch: {Message}", error.Message);
                if (error.Status is 0 or 401 or 403 or 429) throw;
            }
        }
        var withoutWind = await AddWind(stop);
        Calculate();
        UpdateFactors();
        Progress = string.Join(' ', new[]
        {
            failed > 0 ? $"{failed} Flüge konnten noch nicht vollständig geholt werden und sind nicht geprüft." : "",
            withoutWind > 0 ? $"{withoutWind} Flüge warten auf den Wind aus dem Archiv und sind nicht geprüft." : ""
        }.Where(text => text != ""));
    }

    private async Task Keep(FlightBook book, Drone drone, CancellationToken stop)
    {
        var rows = await uavBos.History(book.Device, book.Start - 180, book.End + 180, stop);
        // Rows that stop in the air: the rest may only be on its way. Some flights have none at all, so it does not wait for ever
        var isComplete = rows.Count > 0 && (rows[^1].Time > book.End - 60 || !(rows[^1].Height > 2));
        if (!isComplete && clock.Now - book.End < Incomplete) throw new ServiceException("Die Messwerte sind noch unvollständig", 409);
        var reference = rows.Select(row => row.Place).FirstOrDefault(place => place is not null);
        // Metres instead of the exact place
        var samples = rows.Select(row => row.ToSample(reference ?? default)).Select(sample => sample with
        {
            Position = sample.Position is { } point ? new(Math.Round(point.X, 1), Math.Round(point.Y, 1)) : null
        });
        var cell = reference is { } place ? Cell.Of(place) : (Cell?)null;
        var shown = winds.Shown(book.Device, book.Start, book.End);
        var conditions = winds.Conditions(book.Device, book.Start, book.End);
        database.Execute("""
            INSERT OR IGNORE INTO recording (flightbook, device, name, model, started_at, ended_at, latitude, longitude, samples, wind, wind_source, conditions)
            VALUES (@0, @1, @2, @3, @4, @5, @6, @7, @8, @9, @10, @11)
            """, book.Id, book.Device, drone.Name, drone.Model, book.Start, book.End, cell?.Latitude, cell?.Longitude, Json.Write(samples),
            shown is null ? null : Json.Write(shown), shown is not null ? "live" : cell is not null ? "open" : null, conditions is null ? null : Json.Write(conditions));
    }

    /// <summary>Flights that nobody watched get the forecast from the archive.</summary>
    /// <returns>Number of flights that still have to wait for it.</returns>
    private async Task<int> AddWind(CancellationToken stop)
    {
        var (waiting, silent) = (0, 0);
        var rows = database.Query("SELECT id, latitude, longitude, started_at, ended_at FROM recording WHERE wind_source = 'open'",
            row => (Id: row.GetInt64(0), Cell: new Cell(row.GetDouble(1), row.GetDouble(2)), Start: row.GetDouble(3), End: row.GetDouble(4)));
        for (var i = 0; i < rows.Count && IsQuiet; i++)
        {
            Progress = $"Wind für {rows.Count - i} Flüge wird noch geholt…";
            try
            {
                var forecast = await winds.Archive(rows[i].Cell, rows[i].Start, rows[i].End, stop);
                database.Execute("UPDATE recording SET wind = @0, wind_source = 'archive' WHERE id = @1", Json.Write(new[] { new ShownForecast(0, forecast) }), rows[i].Id);
            }
            catch (ServiceException error)
            {
                log.LogWarning("Wind für einen Flug: {Message}", error.Message);
                // Refused for this place or day: then it is checked without a forecast. One flight must not block the others
                if (error.Status is >= 400 and < 500 and not 429) database.Execute("UPDATE recording SET wind_source = NULL WHERE id = @0", rows[i].Id);
                else waiting++;
                if (error.Status == 429 || (error.Status == 0 && ++silent >= 2)) return waiting + rows.Count - i - 1;
            }
        }
        return waiting;
    }

    private void Calculate()
    {
        var ids = database.Query("SELECT id FROM recording WHERE wind_source IS NOT 'open' AND id NOT IN (SELECT recording FROM result WHERE version = @0) ORDER BY id", row => row.GetInt64(0), Version);
        for (var i = 0; i < ids.Count && IsQuiet; i++)
        {
            Progress = $"{ids.Count - i} Flüge werden noch ausgewertet…";
            var recording = Load(ids[i])!;
            var flights = recording.Type is null ? [] : recording.Flights();
            for (var part = 0; part < flights.Count; part++)
            {
                var summary = Evaluation.Analyse(flights[part], Options(recording, flights[part])!);
                database.Execute("INSERT OR REPLACE INTO result (recording, part, version, summary) VALUES (@0, @1, @2, @3)", recording.Id, part, Version, Json.Write(summary));
                if (summary.Battery is not null) batteries.Seen(recording.Type!, summary.Battery, summary.Cycles, summary.Time);
                foreach (var way in summary.WaysHome.Where(way => way.Excess > LockFrom)) Lock(recording, way);
            }
            // Nothing usable in it: do not try again
            if (flights.Count == 0) database.Execute("INSERT OR REPLACE INTO result (recording, part, version, summary) VALUES (@0, 0, @1, NULL)", recording.Id, Version);
        }
        if (ids.Count > 0) live.Recalculate();
    }

    /// <summary>A way home that needed clearly more than calculated: no calming values for this type until somebody has looked.</summary>
    private void Lock(Recording recording, WayHome way)
    {
        // Also a lock that was already looked at counts, unless the new calculation is worse
        var known = database.First("SELECT id FROM type_lock WHERE type = @0 AND recording = @1 AND ABS(way_home - @2) < 60 AND excess >= @3 LIMIT 1",
            row => row.GetInt64(0), recording.Type!.Id, recording.Id, way.Time, way.Excess - 1);
        if (known == 0) database.Execute("INSERT INTO type_lock (type, recording, way_home, excess, locked_at) VALUES (@0, @1, @2, @3, @4)", recording.Type.Id, recording.Id, way.Time, way.Excess, clock.Now);
    }

    public Recording? Load(long id) => database.First("SELECT id, device, name, model, started_at, samples, wind, wind_source, conditions FROM recording WHERE id = @0", row => new Recording(
        row.GetInt64(0), row.GetString(1), row.GetString(2), row.GetString(3), row.GetDouble(4), Json.Read<List<Sample>>(row.GetString(5))!, Json.Read<List<ShownForecast>>(row.Text(6)), row.Text(7), Json.Read<FlightConditions>(row.Text(8))), id);

    /// <summary>
    /// The conditions that counted in the live display during this flight. Today's settings only count if the program did not run.
    /// </summary>
    public TrackerOptions? Options(Recording recording, Flight flight)
    {
        if (recording.Type is not { } type) return null;
        var list = recording.Conditions?.Shown is { Count: > 0 } known ? known : [new(0, settings.Current.Flight, settings.Current.LightPayload.Contains(recording.Device), 1)];
        ConditionsInForce At(double time)
        {
            var entry = list.LastOrDefault(entry => entry.From <= time) ?? list[0];
            return new(entry.Settings, entry.Light ? 1 : null, entry.BatteryFactor);
        }
        var first = At(flight.Samples[0].Time + 60);
        return new(type)
        {
            Settings = first.Settings, Payload = first.Payload, BatteryFactor = first.BatteryFactor, InForce = At,
            Wind = ShownForecast.Wind(recording.Wind, first.Settings.ReturnHeight), TypedWind = TypedWind.At(recording.Conditions?.Typed ?? [])
        };
    }

    /// <summary>All flights with their battery, the oldest first.</summary>
    public List<KeptFlight> Flights()
    {
        var names = live.Known.ToDictionary(drone => drone.Id, drone => drone.Name);
        var fixedBatteries = database.Query("SELECT recording, part, battery FROM part_battery", row => (Key: (row.GetInt64(0), row.GetInt64(1)), Battery: row.GetInt64(2))).ToDictionary(row => row.Key, row => row.Battery);
        var all = database.Query("""
            SELECT recording.id, result.part, recording.device, recording.name, recording.model, recording.wind_source, result.summary
            FROM result JOIN recording ON recording.id = result.recording WHERE version = @0 AND summary IS NOT NULL
            """, row => new KeptFlight(row.GetInt64(0), row.GetInt64(1), row.GetString(2), names.GetValueOrDefault(row.GetString(2)) ?? row.GetString(3),
            Aircraft.ByModel(row.GetString(4))!.Id, row.Text(5), Json.Read<FlightSummary>(row.GetString(6))!), Version);
        // Entries of the flight book overlap, so a flight can be in two of them. The longer one counts
        var flown = new List<KeptFlight>();
        foreach (var flight in all.OrderByDescending(flight => flight.Summary.Minutes).ThenBy(flight => flight.Recording))
            if (!flown.Any(other => other.Device == flight.Device && flight.Summary.Time < other.End && flight.End > other.Summary.Time)) flown.Add(flight);
        flown.Sort((a, b) => a.Summary.Time.CompareTo(b.Summary.Time));
        var found = batteries.All().Where(battery => battery.Serials is not null).ToDictionary(battery => battery.Serials!, battery => battery.Id);
        foreach (var flight in flown)
        {
            var known = fixedBatteries.TryGetValue((flight.Recording, flight.Part), out var battery);
            // By its serial number there is no doubt
            if (flight.Summary.Battery is { } serials && found.TryGetValue(serials, out var id)) (known, battery, flight.IsFound) = (true, id, true);
            flight.Battery = new()
            {
                Time = flight.Summary.Time, Minutes = flight.Summary.Minutes, From = flight.Summary.From, To = flight.Summary.To, Factor = flight.Summary.Factor,
                Fixed = known, Battery = battery > 0 ? battery : null
            };
        }
        var uses = database.Query("SELECT device, t, battery FROM battery_use ORDER BY t", row => (Device: row.GetString(0), Use: new BatteryUse(row.GetDouble(1), row.GetInt64(2)))).ToLookup(row => row.Device, row => row.Use);
        foreach (var group in flown.GroupBy(flight => flight.Device)) Core.Batteries.Assign(group.Select(flight => flight.Battery), uses[group.Key].ToList());
        return flown;
    }

    public static Dictionary<long, BatteryComparison> Compare(IEnumerable<KeptFlight> flights) =>
        flights.GroupBy(flight => flight.Type).SelectMany(group => Core.Batteries.Compare(group.Select(flight => flight.Battery))).ToDictionary();

    /// <summary>From the comparison of the batteries. It can only shorten the range.</summary>
    public void UpdateFactors()
    {
        // Without the results of all flights a weak battery would lose its factor
        if (database.First("SELECT COUNT(*) FROM recording WHERE id NOT IN (SELECT recording FROM result WHERE version = @0)", row => row.GetInt64(0), Version) > 0) return;
        var compared = Compare(Flights());
        foreach (var battery in batteries.All())
            database.Execute("UPDATE battery SET factor = @0 WHERE id = @1", Core.Batteries.LiveFactor(compared.GetValueOrDefault(battery.Id)), battery.Id);
        live.Recalculate();
    }
}

/// <param name="WindSource">live = the forecast that was shown, archive = loaded afterwards.</param>
public sealed record KeptFlight(long Recording, long Part, string Device, string Drone, string Type, string? WindSource, FlightSummary Summary)
{
    public double End => Summary.Time + Summary.Minutes * 60;
    public BatteryFlight Battery { get; set; } = null!;
    /// <summary>The battery was found by its serial number.</summary>
    public bool IsFound { get; set; }
}
