using System.Collections.Concurrent;
using FlightTime.Core;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;

namespace FlightTime.Server;

/// <summary>A drone in the air, sent every second.</summary>
/// <param name="Position">Latitude and longitude.</param>
/// <param name="Distance">To the take-off point, m.</param>
/// <param name="Battery">Name of the battery of this flight, found by its serial number or chosen.</param>
/// <param name="NewBattery">It was found, but nobody has given it a number yet: its ID.</param>
public sealed record DroneView(
    string Id, string Name, string? Type, FlightState State, Level Level, string Title, string Value, IReadOnlyList<string> Details,
    double Age, double[]? Position, double? Distance, string? Battery, bool IsFound, long? NewBattery, double? ForecastRun);

/// <param name="Problem">Something the crew has to know or to repair, null = all well.</param>
/// <param name="Notes">The same, but it does not concern this display.</param>
/// <param name="Idle">Shown while no drone is in the air.</param>
/// <param name="Unseen">UAV-BOS does not answer, a flying drone could be missed.</param>
/// <param name="Looked">
/// Drones that were read at least once since the start of the program. For all others the pages keep what they showed before.
/// </param>
public sealed record LiveMessage(
    double Time, IReadOnlyList<DroneView> Drones, Statement Idle, string? Problem, IReadOnlyList<string> Notes, bool Unseen, IReadOnlyList<string> Looked, IReadOnlyDictionary<string, ZoneState> Zones);

/// <summary>Sent when something on the map has changed. All points are latitude and longitude.</summary>
/// <param name="Line">Turn line, empty if there is none.</param>
/// <param name="Ahead">Where the drone is when the crew has reacted.</param>
/// <param name="Alarm">Show the way home.</param>
public sealed record MapMessage(string Id, double[]? Home, double[]? Position, double[]? Ahead, IReadOnlyList<double[]> Line, IReadOnlyList<double[]> Trail, bool Alarm, bool Old);

/// <summary>All open pages.</summary>
public sealed class Viewers
{
    private readonly ConcurrentDictionary<string, HubCallerContext> open = new();

    public Viewers(SettingsStore settings) => settings.Changed += (before, after) =>
    {
        // A new password ends all logins, also of pages that are open
        if (before.PasswordHash != after.PasswordHash && before.PasswordHash != "") foreach (var viewer in open.Values) viewer.Abort();
    };

    public void Add(HubCallerContext viewer) => open[viewer.ConnectionId] = viewer;
    public void Remove(HubCallerContext viewer) => open.TryRemove(viewer.ConnectionId, out _);
}

[Authorize]
public sealed class LiveHub(LiveService live, Viewers viewers) : Hub
{
    public override async Task OnConnectedAsync()
    {
        viewers.Add(Context);
        // Everything at once, not only with the next change
        var (message, maps) = live.Snapshot();
        foreach (var map in maps) await Clients.Caller.SendAsync("map", map);
        if (message is not null) await Clients.Caller.SendAsync("live", message);
        await base.OnConnectedAsync();
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        viewers.Remove(Context);
        return base.OnDisconnectedAsync(exception);
    }
}

/// <summary>What other parts of the program want to know about a flying drone.</summary>
public sealed record FlyingDrone(Drone Drone, FlightStatus? Status, Statement Words, double TakeOff);

/// <summary>
/// Fetches the telemetry, follows every flight from its take-off and evaluates it every second. All viewers get the same.
/// </summary>
public sealed class LiveService(
    IUavBos uavBos, WindService winds, SettingsStore settings, Database database, BatteryBook batteries, Clock clock, IHubContext<LiveHub> hub, ZoneStates zones, Notices notices, ILogger<LiveService> log) : BackgroundService
{
    private const double FirstLook = 5400; // how far back to look for the take-off
    private const double PollFlying = 5;
    private const double PollIdle = 15;
    private const double ListEvery = 600;
    private const double Retry = 30;
    private const double HistoryBehind = 10; // older than this: ask for the latest sample, too
    private const double Forget = 1800; // a drone without data is shown that long
    private const double Unseen = 45; // seconds without an answer, then a flying drone could be missed
    private const double BatteryFor = 4 * 3600;
    private const double MapEvery = 10;
    private const double Current = 3; // a message older than this is no longer shown to a new page

    private sealed class LiveDrone(Drone drone)
    {
        public Drone Drone = drone;
        public readonly SortedList<double, RawSample> Rows = [];
        public double HistoryRead;
        // Steady clock
        public double Answered = double.NegativeInfinity;
        public double PulledAt = double.NegativeInfinity;
        public Task Pulling = Task.CompletedTask;
        public double AskedAt = double.NegativeInfinity;
        public Task Asking = Task.CompletedTask;
        public bool Failing;
        public bool Missing; // in the list of UAV-BOS
        public bool Changed = true;
        public bool Unreadable; // in the air, but without a battery value
        public double? LandedAway; // distance to the take-off point
        public double FlownUntil; // end of the last flight

        public GeoPoint? Reference;
        public Flight? Flight;
        public FlightTracker? Tracker;
        public KnownForecast? Forecast;
        public bool HadForecast;
        public bool ForgetRed; // the crew has changed what counts
        public string? Battery;
        public Battery? Found; // by its serial number
        public double BatteryFactor = 1;
        public double LastTime;
        public FlightStatus? Status;
        public Statement Words = Core.Words.Describe(null);
        public MapMessage? Map;
        public double MapAt;
        public bool MapChanged;
        public FlightState MapState;

        public double Newest => Rows.Count > 0 ? Rows.Keys[^1] : 0;
    }

    private readonly Lock gate = new();
    private readonly Dictionary<string, LiveDrone> drones = [];
    private double nextList = double.NegativeInfinity; // steady clock
    private Task listing = Task.CompletedTask;
    private string? listProblem;
    private bool listed;
    private LiveMessage? message;
    private double messageAt; // steady clock
    private HashSet<string> locks = [];

    /// <summary>A drone is in the air, as far as anybody knows. Without a connection an update must still be possible, it can be the cure.</summary>
    public bool IsAnyFlying
    {
        get { lock (gate) return drones.Values.Any(IsFlying); }
    }

    /// <summary>No drone is in the air: time for work that needs the processor or UAV-BOS.</summary>
    public bool IsQuiet
    {
        get { lock (gate) return listed && !drones.Values.Any(IsFlying); }
    }

    public IReadOnlyList<Drone> Known
    {
        get { lock (gate) return drones.Values.Select(drone => drone.Drone).ToList(); }
    }

    private bool IsFlying(LiveDrone drone) => (drone.Flight is not null || drone.Unreadable) && clock.Now - drone.LastTime < Forget;

    /// <summary>What a new page shows first. Nothing if the calculation has stopped: old values must not look new.</summary>
    public (LiveMessage? Message, IReadOnlyList<MapMessage> Maps) Snapshot()
    {
        lock (gate)
        {
            if (Clock.Steady - messageAt > Current) return (null, []);
            return (message, drones.Values.Where(IsFlying).Select(drone => drone.Map).OfType<MapMessage>().ToList());
        }
    }

    public IReadOnlyList<FlyingDrone> Flying()
    {
        lock (gate) return drones.Values.Where(IsFlying).Select(drone => new FlyingDrone(drone.Drone, drone.Status, drone.Words, drone.Flight?.Samples[0].Time ?? 0)).ToList();
    }

    /// <summary>End of the last flight of this drone, seconds since 1970. A battery chosen before that is no longer in it.</summary>
    public double FlownUntil(string device)
    {
        lock (gate) return drones.TryGetValue(device, out var drone) ? drone.FlownUntil : 0;
    }

    /// <summary>Serial numbers of the battery that is in this drone, also on the ground. Null if they are not reported.</summary>
    public string? Serials(string device)
    {
        lock (gate) return drones.TryGetValue(device, out var drone) && drone.Newest > clock.Now - Forget ? drone.Rows.Values[^1].Measured?.Battery : null;
    }

    /// <summary>Line that still counts after these seconds, null if there is none: red, no data, landed.</summary>
    public IReadOnlyList<GeoPoint>? ZoneLine(string device, double seconds) => Zone(device, seconds)?.Line;

    /// <summary>The same with the state for its colour.</summary>
    public (IReadOnlyList<GeoPoint> Line, FlightState State)? Zone(string device, double seconds)
    {
        lock (gate)
        {
            if (!drones.TryGetValue(device, out var drone) || !IsFlying(drone) || IsLocked(drone) || drone.Tracker is not { } tracker || drone.Reference is not { } reference) return null;
            if (tracker.Status(clock.Now) is not { State: FlightState.Ok or FlightState.Yellow or FlightState.Home or FlightState.Near } status) return null;
            return tracker.Border(status, 36, seconds) is { } line ? (line.Select(point => reference.Move(point)).ToList(), status.State) : null;
        }
    }

    /// <summary>Reads the list of drones again without waiting.</summary>
    public void ReadList()
    {
        lock (gate) nextList = double.NegativeInfinity;
    }

    /// <summary>Something that was entered counts at once.</summary>
    public void Recalculate(string? device = null)
    {
        var known = database.Query("SELECT type FROM type_lock WHERE unlocked_at IS NULL", row => row.GetString(0)).ToHashSet();
        lock (gate)
        {
            foreach (var drone in drones.Values) if (device is null || drone.Drone.Id == device) drone.Changed = true;
            locks = known;
        }
    }

    private void SettingsChanged(Settings before, Settings after)
    {
        lock (gate)
        {
            if ((before.UavBosUrl, before.UavBosKey) != (after.UavBosUrl, after.UavBosKey))
            {
                drones.Clear();
                listed = false;
                listProblem = null;
                nextList = double.NegativeInfinity;
            }
            if (before.Flight != after.Flight || !before.LightPayload.SequenceEqual(after.LightPayload)) foreach (var drone in drones.Values) (drone.Changed, drone.ForgetRed) = (true, true);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        settings.Changed += SettingsChanged;
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            Recalculate();
            do
            {
                try
                {
                    Fetch(stop);
                    LiveMessage next;
                    List<MapMessage> maps;
                    lock (gate) (next, maps) = Evaluate();
                    // The words first: they must never wait for the map
                    await hub.Clients.All.SendAsync("live", next, stop);
                    foreach (var map in maps) await hub.Clients.All.SendAsync("map", map, stop);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    // Without a message the pages show after some seconds that nothing counts any more
                    log.LogError(error, "Live-Anzeige");
                }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
    }

    // ---- Requests ----
    private void Fetch(CancellationToken stop)
    {
        if (!uavBos.IsConfigured) return;
        lock (gate)
        {
            var steady = Clock.Steady;
            if (steady >= nextList && listing.IsCompleted)
            {
                nextList = steady + Retry;
                listing = Task.Run(() => List(stop), stop);
            }
            foreach (var drone in drones.Values.Where(drone => drone.Pulling.IsCompleted && steady - drone.PulledAt >= (drone.Newest > clock.Now - 300 ? PollFlying : PollIdle)))
            {
                drone.PulledAt = steady;
                drone.Pulling = Task.Run(() => Pull(drone, stop), stop);
            }
            // The history can be behind or slow. The latest sample is asked for beside it, so that neither waits for the other
            var now = clock.Now;
            foreach (var drone in drones.Values.Where(drone => drone.Asking.IsCompleted && drone.Newest > now - 600 && drone.Newest < now - HistoryBehind && steady - drone.AskedAt >= PollFlying))
            {
                drone.AskedAt = steady;
                drone.Asking = Task.Run(() => Ask(drone, stop), stop);
            }
        }
    }

    private async Task List(CancellationToken stop)
    {
        try
        {
            var list = await uavBos.Drones(stop);
            lock (gate)
            {
                foreach (var drone in list)
                {
                    if (!drones.TryGetValue(drone.Id, out var known)) drones[drone.Id] = known = new(drone);
                    else if (known.Drone != drone) (known.Drone, known.Changed) = (drone, true);
                    known.Missing = false;
                }
                foreach (var (id, drone) in drones.ExceptBy(list.Select(drone => drone.Id), known => known.Key).ToList())
                {
                    // One that is in the air stays, whatever the list says
                    if (IsFlying(drone)) drone.Missing = true;
                    else drones.Remove(id);
                }
                listed = true;
                listProblem = list.Count == 0 ? "UAV-BOS nennt keine Drohnen. Prüfe den Key und das Recht devices:read." : null;
                if (list.Count > 0 && !drones.Values.Any(drone => drone.Missing)) nextList = Clock.Steady + ListEvery;
            }
        }
        catch (ServiceException error)
        {
            lock (gate)
            {
                listProblem = error.Status switch
                {
                    401 => "UAV-BOS nimmt den Key nicht an. Prüfe ihn in den Einstellungen.",
                    403 => "Dem Key für UAV-BOS fehlt das Recht devices:read.",
                    _ => $"{error.Message}."
                };
            }
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogError(error, "Liste der Drohnen");
        }
    }

    private async Task Pull(LiveDrone drone, CancellationToken stop)
    {
        try
        {
            var now = clock.Now;
            // Overlap: a sample can appear later in the history than its time says
            var rows = await uavBos.History(drone.Drone.Id, Math.Max(now - FirstLook, drone.HistoryRead - 20), now + 60, stop);
            lock (gate)
            {
                if (rows.Count > 0) drone.HistoryRead = rows[^1].Time;
                Take(drone, rows);
                (drone.Answered, drone.Failing) = (Clock.Steady, false);
            }
        }
        catch (ServiceException error)
        {
            lock (gate) drone.Failing = true;
            log.LogWarning("{Drone}: {Message}", drone.Drone.Name, error.Message);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            lock (gate) drone.Failing = true;
            log.LogError(error, "{Drone}", drone.Drone.Name);
        }
    }

    private async Task Ask(LiveDrone drone, CancellationToken stop)
    {
        try
        {
            if (await uavBos.Latest(drone.Drone.Id, stop) is { } latest) lock (gate) Take(drone, [latest]);
        }
        catch (ServiceException error)
        {
            // Only an addition to the history
            log.LogInformation("{Drone}, letzter Messwert: {Message}", drone.Drone.Name, error.Message);
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            log.LogError(error, "{Drone}", drone.Drone.Name);
        }
    }

    private void Take(LiveDrone drone, IEnumerable<RawSample> rows)
    {
        foreach (var row in rows) if (drone.Rows.TryAdd(row.Time, row)) drone.Changed = true;
        while (drone.Rows.Count > 0 && drone.Rows.Keys[0] < clock.Now - FirstLook - 600) drone.Rows.RemoveAt(0);
    }

    // ---- Calculation ----
    private bool IsLocked(LiveDrone drone) => drone.Drone.Type is { } type && locks.Contains(type.Id);

    private (LiveMessage, List<MapMessage>) Evaluate()
    {
        var now = clock.Now;
        var maps = new List<MapMessage>();
        var views = new List<DroneView>();
        foreach (var drone in drones.Values)
        {
            try
            {
                if (Evaluate(drone, now, maps) is { } view) views.Add(view);
            }
            catch (Exception error)
            {
                // One drone must not stop the others, and an alarm must not become calm
                log.LogError(error, "{Drone}: Berechnung", drone.Drone.Name);
                if (!IsFlying(drone) && !drone.Rows.Values.Any(row => row.Time > now - 60 && (row.HomeDistance > 100 || row.Height > 2))) continue;
                var alarm = drone.Words.Level == Level.Alarm;
                drone.Words = new(alarm ? Level.Alarm : Level.Grey, alarm ? drone.Words.Title : "Keine Aussage möglich", "Es gelten Controller und Umkehrkarte", ["Die Berechnung ist ausgefallen. Einzelheiten stehen im Protokoll des Programms."]);
                drone.Map = drone.Map is { } map ? map with { Line = [], Ahead = null } : null;
                if (drone.Map is not null) maps.Add(drone.Map);
                views.Add(View(drone, FlightState.Unknown, Math.Max(0, now - drone.LastTime), null));
            }
        }
        var steady = Clock.Steady;
        var unseen = drones.Count == 0 || drones.Values.Any(drone => steady - drone.Answered > Unseen);
        messageAt = steady;
        message = new(now, views.OrderBy(view => view.Name, StringComparer.OrdinalIgnoreCase).ToList(), Idle(now, unseen), Problem(), Notes(), unseen,
            drones.Values.Where(drone => drone.Answered > double.NegativeInfinity).Select(drone => drone.Drone.Id).ToList(), zones.All);
        return (message, maps);
    }

    private DroneView? Evaluate(LiveDrone drone, double now, List<MapMessage> maps)
    {
        var place = drone.Newest > now - Forget ? Place(drone) : null;
        var forecast = place is { } here ? winds.For(here) : null;
        // A known forecast is never replaced by none. It gets older, and that counts
        if (forecast is not null && !ReferenceEquals(forecast, drone.Forecast)) (drone.Forecast, drone.Changed) = (forecast, true);
        if (drone.Changed)
        {
            Rebuild(drone, place);
            drone.Changed = false; // not before it has worked
        }
        if (!IsFlying(drone))
        {
            if (drone.Map is not null) winds.ForgetShown(drone.Drone.Id);
            (drone.Map, drone.Status) = (null, null);
            return null;
        }
        if (drone.Tracker is not null)
        {
            winds.NoteShown(drone.Drone.Id, drone.Forecast);
            winds.NoteConditions(drone.Drone.Id, new(now, settings.Current.Flight, settings.Current.LightPayload.Contains(drone.Drone.Id), drone.BatteryFactor));
        }
        return Look(drone, now, maps);
    }

    private DroneView Look(LiveDrone drone, double now, List<MapMessage> maps)
    {
        var locked = IsLocked(drone);
        drone.Status = drone.Tracker?.Status(now);
        drone.Words = drone.Unreadable ? new(Level.Grey, "Keine Aussage möglich", "Es gelten Controller und Umkehrkarte", ["UAV-BOS liefert für diese Drohne keinen Akkustand oder keine Höhe."])
            : drone.Drone.Type is null ? new(Level.Grey, "Keine Aussage möglich", "", ["Für diesen Drohnentyp gibt es keine Werte."])
            : Words.Describe(drone.Status, locked);
        var state = drone.Status?.State ?? FlightState.Unknown;
        var age = drone.Status?.Age ?? Math.Max(0, now - drone.LastTime);
        double[]? Point(Vec? point) => point is { } metres && drone.Reference is { } reference ? Pair(reference.Move(metres)) : null;
        // The line takes some milliseconds, so only after a change
        if (drone.MapChanged || drone.MapState != state || now - drone.MapAt >= MapEvery || drone.Map is null)
        {
            (drone.MapChanged, drone.MapState, drone.MapAt) = (false, state, now);
            var status = drone.Status;
            var line = status is null || locked ? null : drone.Tracker!.Border(status);
            var home = drone.Tracker?.Home;
            var ahead = !locked && state is FlightState.Ok or FlightState.Yellow or FlightState.Red && home is { } start && status!.AheadPosition is { } point ? start + point : (Vec?)null;
            drone.Map = new(drone.Drone.Id, Point(home), Position(drone), Point(ahead), line?.Select(edge => Point(edge)!).ToList() ?? [],
                drone.Flight?.Samples.Where(sample => sample.Position is not null).Select(sample => Point(sample.Position)!).ToList() ?? [],
                state is FlightState.Red or FlightState.NoReturn or FlightState.Failure, age > FlightSettings.DataAge);
            maps.Add(drone.Map);
        }
        return View(drone, state, age, drone.Status?.Distance);
    }

    private static DroneView View(LiveDrone drone, FlightState state, double age, double? distance) => new(
        drone.Drone.Id, drone.Drone.Name, drone.Drone.Type?.Id, state, drone.Words.Level, drone.Words.Title, drone.Words.Value, drone.Words.Details,
        Math.Round(age), Position(drone), distance is { } metres ? Math.Round(metres) : null, drone.Battery, drone.Found is not null, drone.Found is { IsNamed: false } ? drone.Found.Id : null, drone.Forecast?.Forecast.Run);

    private static double[]? Position(LiveDrone drone) =>
        drone.Flight?.Samples.LastOrDefault(sample => sample.Position is not null)?.Position is { } metres && drone.Reference is { } reference ? Pair(reference.Move(metres))
        : drone.Unreadable && Place(drone) is { } place ? Pair(place) : null;

    private static double[] Pair(GeoPoint point) => [Math.Round(point.Latitude, 6), Math.Round(point.Longitude, 6)];

    private static GeoPoint? Place(LiveDrone drone)
    {
        for (var i = drone.Rows.Count - 1; i >= 0; i--) if (drone.Rows.Values[i].Place is { } place) return place;
        return null;
    }

    /// <summary>Everything is calculated from the samples since take-off, so a restart gives the same.</summary>
    private void Rebuild(LiveDrone drone, GeoPoint? place)
    {
        drone.LastTime = drone.Newest;
        // On the ground the reference moves along: the next flight can be a hundred kilometres away
        if ((drone.Flight is null || drone.Reference is null) && place is not null) drone.Reference = place;
        var reference = drone.Reference ?? default;
        var flights = Telemetry.SplitFlights(Telemetry.Clean(drone.Rows.Values.Select(row => row.ToSample(reference))));
        var flight = flights.LastOrDefault();
        if (flight is { Ended: true } or { Landed: true })
        {
            // Not for a flight that was cut off by a gap: where it landed is unknown then
            drone.LandedAway = flight.Landed && flight.Samples[^1].HomeDistance is > 100 and var away ? away : null;
            drone.FlownUntil = flight.Samples[^1].Time;
            flight = null;
        }
        else if (flight is not null)
        {
            drone.LandedAway = null;
        }
        drone.Unreadable = flight is null && IsUnreadable(drone);
        drone.MapChanged = true;
        if (flight is null || drone.Drone.Type is not { } type)
        {
            (drone.Flight, drone.Tracker, drone.Battery, drone.Found) = (flight, null, null, null);
            return;
        }
        var id = drone.Drone.Id;
        var current = settings.Current;
        var takeOff = flight.Samples[0].Time;
        var isSame = drone.Flight is { } earlier && takeOff <= earlier.Samples[^1].Time;
        // At the start of a flight only a forecast for this place counts
        if (!isSame && place is { } start && drone.Forecast?.IsNear(start) == false) drone.Forecast = null;
        // First everything that can fail, until then the old values count
        var typed = database.Query("SELECT t, speed FROM typed_wind WHERE device = @0 AND t > @1", row => new TypedWind(row.GetDouble(0), row.GetDouble(1)), id, takeOff - TypedWind.CountsFor);
        var uses = database.Query("SELECT battery_use.t, battery.id, battery.label, battery.factor FROM battery_use JOIN battery ON battery.id = battery_use.battery WHERE device = @0 AND t > @1 ORDER BY t",
            row => (Use: new BatteryUse(row.GetDouble(0), row.GetInt64(1)), Label: row.GetString(2), Factor: row.Number(3) ?? 1), id, takeOff - BatteryFor);
        // The battery is only named if it can not have been changed since the choice. For the calculation the weakest one counts
        var flown = flights.Select(part => new BatteryFlight
        {
            Time = part.Samples[0].Time, Minutes = (part.Samples[^1].Time - part.Samples[0].Time) / 60, From = part.Samples[0].Percent!.Value, To = part.Samples[^1].Percent!.Value
        }).ToList();
        Core.Batteries.Assign(flown, uses.Select(use => use.Use).ToList());
        var factor = uses.Select(use => use.Factor).DefaultIfEmpty(1).Max();
        var known = uses.LastOrDefault(use => use.Use.Battery == flown[^1].Battery);
        // The serial number knows better
        var found = flight.Samples.LastOrDefault(sample => sample.Measured?.Battery is not null) is { Measured: { } measured } last
            ? batteries.Seen(type, measured.Battery!, measured.Cycles, last.Time) : null;
        if (found is { IsNamed: false } && flown[^1].Battery is { } entered) found = batteries.Learn(found, entered);
        var (label, weakness) = found is not null ? (found.Label, found.Factor) : known.Label is not null ? (known.Label, known.Factor) : (null, factor);
        var forecast = drone.Forecast?.Forecast;
        var tracker = Replay.Follow(flight, new(type)
        {
            Settings = current.Flight, Wind = time => forecast?.At(time, current.Flight.ReturnHeight), TypedWind = TypedWind.At(typed),
            Payload = current.LightPayload.Contains(id) ? 1 : null, BatteryFactor = weakness
        }).Tracker;
        if (isSame && !drone.ForgetRed && drone.Tracker is { } before && drone.HadForecast == forecast is not null) tracker.KeepRed(before);
        (drone.Flight, drone.Tracker, drone.Battery, drone.Found, drone.BatteryFactor) = (flight, tracker, label, found, weakness);
        (drone.HadForecast, drone.ForgetRed) = (forecast is not null, false);
    }

    /// <summary>The drone reports something from the air, but not what is needed to notice a flight.</summary>
    private static bool IsUnreadable(LiveDrone drone)
    {
        var recent = drone.Rows.Values.Where(row => row.Time > drone.Newest - 60).ToList();
        return recent.Count(row => (row.Percent is null || row.Height is null) && (row.HomeDistance > 100 || row.Height > 2)
            && (row.Remaining > 0 || recent[0].HomeDistance is null || Math.Abs(row.HomeDistance.GetValueOrDefault() - recent[0].HomeDistance.GetValueOrDefault()) > 20)) >= 2;
    }

    // ---- Notes ----
    private string? Problem()
    {
        if (!uavBos.IsConfigured) return "UAV-BOS ist noch nicht eingetragen. Das geht in den Einstellungen.";
        if (listProblem is not null) return listProblem;
        static string Names(IEnumerable<LiveDrone> some) => string.Join(", ", some.Select(drone => drone.Drone.Name));
        if (drones.Values.Where(drone => drone.Failing).ToList() is { Count: > 0 } failing) return $"UAV-BOS antwortet nicht für {Names(failing)}. Eine Drohne in der Luft wird vielleicht nicht erkannt.";
        return drones.Values.Where(drone => drone.Missing).ToList() is { Count: > 0 } missing ? $"UAV-BOS nennt {Names(missing)} nicht mehr in der Geräteliste. Die Anzeige läuft weiter." : null;
    }

    private List<string> Notes() =>
    [
        .. zones.All.Where(zone => zone.Value.Failed).Select(zone => $"Umkehrgrenze in UAV-BOS für {(drones.TryGetValue(zone.Key, out var drone) ? drone.Drone.Name : "eine Drohne")}: {zone.Value.Text}"),
        .. notices.All
    ];

    private Statement Idle(double now, bool unseen)
    {
        if (!listed && listProblem is null && uavBos.IsConfigured) return new(Level.Grey, "Wird geladen…", "", []);
        var place = drones.Values.Where(drone => drone.Rows.Count > 0).OrderByDescending(drone => drone.LastTime).Select(Place).FirstOrDefault(place => place is not null) ?? settings.Current.Place;
        var type = drones.Values.Select(drone => drone.Drone.Type).FirstOrDefault(type => type is not null) ?? Aircraft.M30T;
        List<string> lines =
        [
            .. drones.Values.Where(drone => drone.LandedAway is not null && now - drone.LastTime < Forget).Select(drone => $"{drone.Drone.Name} ist gelandet, {Words.Distance(drone.LandedAway!.Value)} vom Startpunkt."),
            .. Words.DescribeWind(place is { } known ? winds.For(known)?.Forecast.At(now) : null, type)
        ];
        return unseen
            ? new(Level.Grey, "Keine Aussage möglich", "", ["Von UAV-BOS kommen keine Messwerte. Eine Drohne in der Luft wäre hier nicht zu sehen.", .. lines])
            : new(Level.Normal, "Keine Drohne in der Luft", "", lines);
    }
}

/// <summary>Is the line of a drone visible in UAV-BOS?</summary>
public sealed record ZoneState(string Text, bool Failed);

public sealed class ZoneStates
{
    private readonly ConcurrentDictionary<string, ZoneState> states = new();
    public IReadOnlyDictionary<string, ZoneState> All => states;
    public void Set(string device, string text, bool failed = false) => states[device] = new(text, failed);
    public void Clear(string device) => states.TryRemove(device, out _);
}

/// <summary>Problems of other parts of the program that the crew should see.</summary>
public sealed class Notices
{
    private readonly ConcurrentDictionary<string, string> texts = new();
    public IEnumerable<string> All => texts.Values;

    /// <param name="text">Empty: all is well again.</param>
    public void Set(string part, string text)
    {
        if (text == "") texts.TryRemove(part, out _);
        else texts[part] = text;
    }
}
