using FlightTime.Core;

namespace FlightTime.Server;

/// <summary>
/// Stands in for UAV-BOS and the forecast: made-up drones fly again and again, for training and to show the program. Everything
/// else is the same program.
/// </summary>
public sealed class Demo : IUavBos, IWindSource
{
    private sealed record Loop(Drone Drone, GeoPoint Home, (double Speed, double From) Wind, IReadOnlyList<Scenario> Scenarios, double FirstStart);

    /// <param name="Battery">Number written on it.</param>
    private sealed record Run(double Start, SimulatedFlight Flight, int Battery);

    private const double Pause = 45;
    private const double PastFlights = 48;
    private const string Mission = "00000000-0000-4000-8000-000000000001";

    private readonly Clock clock;
    private readonly double begin;
    private readonly List<Loop> loops;
    private readonly Dictionary<string, List<Run>> runs = [];
    private readonly Lock gate = new();
    private int elements;

    public Demo(Clock clock, Database database, SettingsStore settings, IConfiguration configuration)
    {
        this.clock = clock;
        // --DemoAge=200: the first flight began 200 seconds ago
        begin = clock.Now - configuration.GetValue("DemoAge", 0.0);
        Scenario Take(string id, (double, double) wind) => Scenario.All.Single(scenario => scenario.Id == id) with { Wind = wind };
        (double, double) west = (8, 300), light = (5, 270);
        loops =
        [
            new(new("demo-1", "Drohne 1", "Matrice 30T"), new(54.128, 8.857), west, [Take("tailwind", west), Take("upwind", west), Take("battery", west)], 0),
            new(new("demo-2", "Drohne 2", "Matrice 4T"), new(54.306, 8.604), light, [Take("search", light), Take("gap", light)], 60)
        ];
        if (settings.Current.Place is null) settings.Update(current => current with { Place = loops[0].Home });
        AddBatteries(database);
    }

    public bool IsConfigured => true;

    public Task<IReadOnlyList<Drone>> Drones(CancellationToken stop) => Task.FromResult<IReadOnlyList<Drone>>(loops.Select(loop => loop.Drone).ToList());

    public Task<IReadOnlyList<RawSample>> History(string device, double from, double to, CancellationToken stop)
    {
        var loop = loops.Single(loop => loop.Drone.Id == device);
        var until = Math.Min(to, clock.Now);
        IEnumerable<Run> flights = until < begin ? [Past(loop, PastTimes(loop).First(flight => flight.Start < to && flight.Start + 7200 > from))] : Runs(loop, until);
        return Task.FromResult<IReadOnlyList<RawSample>>(
            (from run in flights from sample in run.Flight.Samples where sample.Time >= @from && sample.Time <= until
             let place = loop.Home.Move(sample.Position!.Value)
             select new RawSample(sample.Time, sample.Percent, sample.Remaining, place.Latitude, place.Longitude, sample.Height, sample.HomeDistance, Measure(loop, run, sample))).ToList());
    }

    /// <summary>What a real drone reports in addition: wind, need for the way home, batteries.</summary>
    private static Measured Measure(Loop loop, Run run, Sample sample)
    {
        var type = loop.Drone.Type!;
        var distance = sample.Position!.Value.Length;
        var wind = Wind.Vector(loop.Wind.Speed, Math.Round(loop.Wind.From / 45) * 45);
        var cost = distance < 1 ? 0 : Way.CostPerMetre(type, sample.Position.Value * (-1 / distance), new(type.Hover, [Wind.Vector(loop.Wind.Speed, loop.Wind.From)], 0, double.NegativeInfinity, Air.Standard, 15)) * distance;
        var flying = sample.Height > 2;
        return new(flying ? wind : null, flying && double.IsFinite(cost) ? Math.Round(cost + 5) : null, 29, type.Rounding > 1 ? 1 : null, Serials(type, run.Battery), (int)(type.CycleLimit * (run.Battery > 14 ? 0 : 0.3 + 0.18 * ((run.Battery - 1) % 10))));
    }

    private static string Serials(Aircraft type, int battery) => type.Rounding > 1 ? $"DEMO{battery:00}A+DEMO{battery:00}B" : $"DEMO{battery:00}";

    public async Task<RawSample?> Latest(string device, CancellationToken stop) => (await History(device, clock.Now - 60, clock.Now, stop)).LastOrDefault();

    private List<Run> Runs(Loop loop, double until)
    {
        lock (gate)
        {
            if (!runs.TryGetValue(loop.Drone.Id, out var list)) runs[loop.Drone.Id] = list = [];
            while (true)
            {
                var start = list.Count == 0 ? begin + loop.FirstStart : list[^1].Flight.Samples[^1].Time + Pause;
                if (start > until) return [.. list];
                // The second drone flies with a battery that nobody has given a number yet
                list.Add(new(start, loop.Scenarios[list.Count % loop.Scenarios.Count].Fly(start), loop == loops[0] ? 1 + list.Count % 4 : 15));
            }
        }
    }

    // ---- Flights of the last weeks, for the evaluation ----
    private sealed record PastFlight(int Number, double Start, int Battery);

    private IEnumerable<PastFlight> PastTimes(Loop loop)
    {
        // The days only move on every three days, otherwise there would be other flights with every start
        var today = Math.Floor(begin / (3 * 86400)) * 3 * 86400;
        for (var i = 0; i < PastFlights / 2; i++) yield return new(i, today - (3 + 3 * i) * 86400 + 36000 + loops.IndexOf(loop) * 5400, i % 4);
    }

    private static Run Past(Loop loop, PastFlight past)
    {
        var dice = new Dice((uint)(past.Number * 7 + loop.Drone.Id[^1]));
        var angle = 2 * Math.PI * dice.Next();
        var far = 700 + 1500 * dice.Next();
        // The third battery is weak
        var consumption = Math.Exp(0.04 * dice.Normal()) * (past.Battery == 2 ? 1.17 : 0.97);
        var options = new SimulationOptions(loop.Drone.Type!)
        {
            Percent = 95 + Math.Floor(5 * dice.Next()), Wind = Wind.Vector(loop.Wind.Speed * (0.8 + 0.3 * dice.Next()), loop.Wind.From + 12 * dice.Normal()), Consumption = consumption, Seed = (uint)past.Number + 50, Start = past.Start
        };
        var target = new Vec(Math.Sin(angle), Math.Cos(angle)) * far;
        return new(past.Start, Simulation.Fly(options, Simulation.Route([new(target, 13, 120 + 240 * dice.Next())])), First(loop) + past.Battery);
    }

    private static int First(Loop loop) => loop.Drone.Id == "demo-1" ? 1 : 11;

    private void AddBatteries(Database database)
    {
        foreach (var loop in loops)
        {
            var type = loop.Drone.Type!;
            for (var i = 0; i < 4; i++)
                database.Execute("INSERT OR IGNORE INTO battery (type, label, serials, cycles, cycles_on) VALUES (@0, @1, @2, @3, @4)", type.Id, $"{First(loop) + i}", Serials(type, First(loop) + i), (int)(type.CycleLimit * (0.3 + 0.18 * i)), begin);
        }
    }

    public Task<IReadOnlyList<FlightBook>> FlightBooks(CancellationToken stop) => Task.FromResult<IReadOnlyList<FlightBook>>(
        loops.SelectMany(loop => PastTimes(loop).Select(past => new FlightBook($"{loop.Drone.Id}-{past.Start:F0}", loop.Drone.Id, past.Start + 30, Past(loop, past).Flight.Samples[^1].Time))).ToList());

    // ---- Forecast: the same as the wind in which the drones fly ----
    private Forecast Known(Cell cell, double from, double to, double run)
    {
        var (speed, direction) = loops.MinBy(loop => new Vec(loop.Home.Latitude - cell.Latitude, loop.Home.Longitude - cell.Longitude).Length)!.Wind;
        var time = Enumerable.Range(0, (int)((to - from) / 3600) + 2).Select(hour => Math.Floor(from / 3600) * 3600 + hour * 3600).ToList();
        List<double?> Every(double value) => time.Select(_ => (double?)value).ToList();
        return new(run, [new(time, Every(14), Every(1013), Every(speed), Every(direction), Every(speed), Every(direction), Every(speed), Every(direction))]);
    }

    public Task<Forecast> Load(Cell cell, double now, double? lastRun, CancellationToken stop) => Task.FromResult(Known(cell, now - 7200, now + 48 * 3600, Math.Floor(now / 10800) * 10800 - 7200));

    public Task<Forecast> Archive(Cell cell, double from, double to, CancellationToken stop) => Task.FromResult(Known(cell, from, to, from - 3 * 3600));

    // ---- Missions ----
    public Task<IReadOnlyList<Mission>> Missions(CancellationToken stop) => Task.FromResult<IReadOnlyList<Mission>>([new(Mission, "Übung Personensuche, Musterstadt")]);

    public Task<IReadOnlyList<string>> DrawZone(string mission, ZoneLook look, IReadOnlyList<GeoPoint> line, MapLayer? layer, CancellationToken stop) =>
        Task.FromResult<IReadOnlyList<string>>([$"demo-element-{begin:F0}-{Interlocked.Increment(ref elements)}"]);

    public Task<IReadOnlyList<string>> FindZones(string mission, string mark, CancellationToken stop) => Task.FromResult<IReadOnlyList<string>>([]);

    public Task<bool> ChangeZone(string mission, string element, ZoneLook look, IReadOnlyList<GeoPoint> line, bool show, CancellationToken stop) => Task.FromResult(true);
    public Task<bool> HideZone(string mission, string element, CancellationToken stop) => Task.FromResult(true);
    public Task<MapLayer> Layer(string mission, string name, string description, CancellationToken stop) => Task.FromResult(new MapLayer("demo-layer", null));

    public Task RemoveZone(string mission, string element, CancellationToken stop) => Task.CompletedTask;
}
