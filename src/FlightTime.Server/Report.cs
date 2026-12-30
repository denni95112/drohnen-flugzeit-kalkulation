using FlightTime.Core;

namespace FlightTime.Server;

public enum Mark
{
    None,
    Good,
    Warning,
    Stop
}

public sealed record LockView(string Type, double Time, double Excess);
/// <param name="Against">Flights with a way home against at least 4 m/s.</param>
/// <param name="Fast">Of these with at least 15 m/s through the air.</param>
public sealed record ProofView(string Type, int WaysHome, int Against, int NeededAgainst, int Fast, int NeededFast, int Late, string Verdict);
public sealed record WayHomeView(string Type, string? WindSource, WayHome Way);
/// <param name="IsFound">By its serial number, so the cycles come from UAV-BOS.</param>
public sealed record BatteryView(long Id, string Type, string Label, bool IsFound, bool IsNamed, Mark Mark, string State, int Flights, double? More, double? Uncertain, long? Cycles, int CycleLimit, bool Retired);
public sealed record FlightView(long Recording, long Part, double Time, string Drone, string Type, double Minutes, double From, double To, double Farthest, double? Factor, long? Battery, bool IsFound);
public sealed record ReportView(string Progress, IReadOnlyList<LockView> Locks, IReadOnlyList<ProofView> Proof, IReadOnlyList<WayHomeView> WaysHome, IReadOnlyList<BatteryView> Batteries, IReadOnlyList<FlightView> Flights);

/// <summary>What the page "Auswertung" shows: was the calculation careful enough, and how good are the batteries?</summary>
public static class Report
{
    private const double AirspeedFast = 15;
    private const int NeededAgainst = 10;
    private const int NeededFast = 3;

    public static ReportView Create(Archive archive, BatteryBook batteries, Database database)
    {
        var flights = archive.Flights();
        flights.Reverse(); // the newest first
        var ways = flights.SelectMany(flight => flight.Summary.WaysHome.Select(way => (Flight: flight, Way: way))).OrderByDescending(item => item.Way.Time).ToList();
        var locks = database.Query("SELECT type, way_home, MAX(excess) FROM type_lock WHERE unlocked_at IS NULL GROUP BY type", row => new LockView(row.GetString(0), row.GetDouble(1), row.GetDouble(2)));
        var compared = Archive.Compare(flights);
        return new(archive.Progress, locks,
            flights.Select(flight => flight.Type).Distinct().Order().Select(type => Proof(type, ways.Where(item => item.Flight.Type == type).ToList())).ToList(),
            ways.Select(item => new WayHomeView(item.Flight.Type, item.Flight.WindSource, item.Way)).ToList(),
            batteries.All().Select(battery => View(battery, compared.GetValueOrDefault(battery.Id), flights.Where(flight => flight.Battery.Battery == battery.Id).ToList())).ToList(),
            flights.Select(flight => new FlightView(flight.Recording, flight.Part, flight.Summary.Time, flight.Drone, flight.Type, flight.Summary.Minutes, flight.Summary.From, flight.Summary.To,
                flight.Summary.Farthest, flight.Summary.Factor, flight.Battery.Battery, flight.IsFound)).ToList());
    }

    private static ProofView Proof(string type, List<(KeptFlight Flight, WayHome Way)> ways)
    {
        // Several ways home of one flight are one piece of evidence
        static int FlightsOf(IEnumerable<(KeptFlight Flight, WayHome Way)> some) => some.Select(item => (item.Flight.Recording, item.Flight.Part)).Distinct().Count();
        // Evidence is only what was calculated with the forecast shown at that time
        var against = ways.Where(item => item.Flight.WindSource == "live" && item.Way is { Arrived: true, WindKnown: true, Headwind: >= 4 }).ToList();
        var fast = against.Where(item => item.Way.Speed + item.Way.Headwind >= AirspeedFast).ToList();
        var late = ways.Count(item => item.Way.Excess > 0);
        var missing = Math.Max(0, Math.Max(NeededAgainst - FlightsOf(against), NeededFast - FlightsOf(fast)));
        var verdict = late > 0 ? "bleibt, zu später Alarm" : missing > 0 ? $"noch {missing} Flüge" : ways.Any(item => !item.Way.Arrived) ? "erst Flüge ohne Heimkehr klären" : "Kriterien erfüllt, ihr entscheidet";
        return new(type, ways.Count, FlightsOf(against), NeededAgainst, FlightsOf(fast), NeededFast, late, verdict);
    }

    private static BatteryView View(Battery battery, BatteryComparison? comparison, List<KeptFlight> own)
    {
        var limit = Aircraft.ById(battery.Type)!.CycleLimit;
        // The counter of DJI. If it was entered by hand, plus what was flown since then
        var cycles = battery.Serials is not null ? battery.Cycles : battery.Cycles + (long)Math.Round(own.Where(flight => flight.Summary.Time > battery.CyclesOn).Sum(flight => flight.Summary.From - flight.Summary.To) / 100);
        var comparable = comparison is { Flights: >= 5, More: not null };
        var (mark, state) = battery.Retired ? (Mark.None, "ausgemustert")
            : cycles >= limit ? (Mark.Stop, "DJI-Grenze erreicht")
            : comparison is { Flights: >= 10, More: >= 25 } ? (Mark.Stop, "zu schwach")
            : comparison is { Weak: true } ? (Mark.Warning, "schwächer als die anderen")
            : cycles >= 0.8 * limit ? (Mark.Warning, "bald an der DJI-Grenze")
            : !comparable ? (Mark.None, "noch nicht messbar")
            : (Mark.Good, "unauffällig");
        return new(battery.Id, battery.Type, battery.Label, battery.Serials is not null, battery.IsNamed, mark, state, own.Count, comparable ? comparison!.More : null, comparable ? comparison!.Uncertain : null, cycles, limit, battery.Retired);
    }
}

// ---- Replay ----

/// <param name="Id">demo-... or flight-recording-part.</param>
public sealed record ReplayChoice(string Id, string Title, string Type);

/// <summary>One moment of a flight as it would have been seen live. Points are metres from the take-off point.</summary>
public sealed record ReplayStep(
    double Time, FlightState State, Level Level, string Title, string Value, IReadOnlyList<string> Details, double Percent, double? Arrival, double? Distance, double Floor,
    double[]? Position, double[]? Ahead, IReadOnlyList<double[]>? Line);

public sealed record ReplayView(string Title, string Note, string Type, IReadOnlyList<ReplayStep> Steps, IReadOnlyList<double[]> Trail);

public enum ReplayForecast
{
    Known,
    Calm,
    Turned,
    None
}

public static class ReplayBuilder
{
    public static List<ReplayChoice> Choices(Archive archive) =>
    [
        .. Scenario.All.Select(scenario => new ReplayChoice($"demo-{scenario.Id}", scenario.Title, scenario.Type.Id)),
        .. archive.Flights().AsEnumerable().Reverse().Where(flight => flight.Summary.Farthest >= 300).Select(flight =>
            new ReplayChoice($"flight-{flight.Recording}-{flight.Part}", $"{flight.Drone}, {Clock.Day(flight.Summary.Time)}, {Words.Number(flight.Summary.Minutes)} min, bis {Words.Distance(flight.Summary.Farthest)}", flight.Type))
    ];

    /// <param name="floor">Lowest battery at landing, null = as set.</param>
    public static ReplayView? Create(string id, Archive archive, ReplayForecast forecast, double? floor, bool? light)
    {
        Flight? flight;
        TrackerOptions? options;
        string title, note = "";
        if (Scenario.All.FirstOrDefault(item => id == $"demo-{item.Id}") is { } scenario)
        {
            flight = Telemetry.SplitFlights(Telemetry.Clean(scenario.Fly().Samples)).LastOrDefault();
            options = new(scenario.Type) { Wind = _ => scenario.Known };
            title = scenario.Title;
            note = $"Erfundener Flug. Wind in Flughöhe {Words.Number(scenario.Wind.Speed)} m/s aus {Words.Direction(scenario.Wind.From)}, vorhergesagt {Words.Number(scenario.Known.Vectors[0].Length)} m/s.";
        }
        else if (id.Split('-') is ["flight", var number, var part] && long.TryParse(number, out var recordingId) && int.TryParse(part, out var index) && archive.Load(recordingId) is { } recording)
        {
            flight = recording.Flights().ElementAtOrDefault(index);
            options = flight is null ? null : archive.Options(recording, flight);
            title = $"{recording.Name}, {Clock.Day(recording.Start)}";
            note = recording.WindSource switch
            {
                "live" => "Mit der Vorhersage, die damals angezeigt wurde.",
                "archive" => "Mit der Vorhersage aus dem Archiv, die Live-Anzeige lief damals nicht.",
                _ => "Ohne Windvorhersage."
            };
        }
        else
        {
            return null;
        }
        if (flight is null || options is null) return null;
        var known = options.Wind;
        options = options with
        {
            Settings = floor is { } percent ? options.Settings with { Floor = percent } : options.Settings,
            // A choice on the page counts for the whole flight
            InForce = floor is null ? options.InForce : null,
            Payload = light is null ? options.Payload : light.Value ? 1 : null,
            Wind = forecast switch
            {
                ReplayForecast.None => _ => null,
                ReplayForecast.Calm => time => known(time) is { } wind ? wind with { Vectors = wind.Vectors.Select(_ => Vec.Zero).ToList() } : null,
                ReplayForecast.Turned => time => known(time) is { } wind ? wind with { Vectors = wind.Vectors.Select(vector => vector * -1).ToList() } : null,
                _ => known
            }
        };
        var origin = Telemetry.FindHome(flight.Ground, flight.Samples) ?? flight.Samples.Select(sample => sample.Position).FirstOrDefault(position => position is not null) ?? Vec.Zero;
        double[]? Point(Vec? point) => point is { } value ? [Math.Round(value.X - origin.X), Math.Round(value.Y - origin.Y)] : null;
        var start = flight.Samples[0].Time;
        var steps = new List<ReplayStep>();
        Replay.Follow(flight, options, null, (tracker, status) =>
        {
            var words = Words.Describe(status);
            var ahead = status.State is FlightState.Ok or FlightState.Yellow or FlightState.Red && tracker.Home is { } home && status.AheadPosition is { } point ? home + point : (Vec?)null;
            steps.Add(new(status.Time - start, status.State, words.Level, words.Title, words.Value, words.Details, status.Percent,
                status.Arrival is { } arrival ? Math.Max(-1, Math.Round(arrival, 1)) : null, status.Distance is { } metres ? Math.Round(metres) : null, status.Floor,
                Point(tracker.Last?.Position), Point(ahead), tracker.Border(status)?.Select(edge => Point(edge)!).ToList()));
        });
        return new(title, note, options.Type.Id, steps, flight.Samples.Where(sample => sample.Position is not null).Select(sample => (double[])[Math.Round(sample.Time - start), .. Point(sample.Position)!]).ToList());
    }
}
