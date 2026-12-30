using System.IO.Compression;
using System.Text.Json;

namespace FlightTime.Core.Tests;

/// <summary>
/// The first implementation was written in JavaScript and checked with real flights. Its results for 57 made-up cases are kept
/// in Data/golden.json.gz, this one has to give the same.
/// </summary>
public class GoldenTests
{
    private const double Tolerance = 1e-6;
    private static readonly JsonElement Golden = Read();

    private static JsonElement Read()
    {
        // GOLDEN_FILE: the same from real flights, they never belong in the repository
        using var file = File.OpenRead(Environment.GetEnvironmentVariable("GOLDEN_FILE") ?? Path.Combine(AppContext.BaseDirectory, "Data", "golden.json.gz"));
        using var unpacked = new GZipStream(file, CompressionMode.Decompress);
        return JsonDocument.Parse(unpacked).RootElement;
    }

    private static double? Value(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Number => element.GetDouble(),
        JsonValueKind.String when element.GetString() == "-inf" => double.NegativeInfinity,
        _ => null
    };

    private static double? Value(JsonElement parent, string name) => parent.TryGetProperty(name, out var element) ? Value(element) : null;

    private static Vec Point(JsonElement pair) => new(pair[0].GetDouble(), pair[1].GetDouble());

    private static Sample Row(JsonElement row)
    {
        var x = Value(row[3]);
        return new(row[0].GetDouble(), Value(row[1]), Value(row[2]), x is null ? null : new Vec(x.Value, Value(row[4])!.Value), Value(row[5]), Value(row[6]));
    }

    private static void Same(double? expected, double? actual, string what)
    {
        if (expected is null || actual is null || double.IsInfinity(expected.Value)) Assert.True(expected.Equals(actual), $"{what}: {expected} expected, {actual} calculated");
        else Assert.True(Math.Abs(expected.Value - actual.Value) <= Tolerance * Math.Max(1, Math.Abs(expected.Value)), $"{what}: {expected} expected, {actual} calculated");
    }

    private static Wind? ReadWind(JsonElement wind) => wind.ValueKind != JsonValueKind.Object ? null : new(
        wind.GetProperty("vectors").EnumerateArray().Select(Point).ToList(), wind.GetProperty("age").GetDouble(), Value(wind, "temperature"), Value(wind, "pressure"));

    private static TrackerOptions Options(JsonElement options)
    {
        var settings = new FlightSettings();
        var changed = options.GetProperty("settings");
        if (Value(changed, "floor") is { } floor)
            settings = new() { Floor = floor, ReturnHeight = Value(changed, "returnHeight")!.Value, MinHeadwind = Value(changed, "minHeadwind")!.Value, ColdFloor = changed.GetProperty("coldFloor").GetBoolean() };
        var wind = options.TryGetProperty("wind", out var known) ? ReadWind(known) : null;
        return new(Aircraft.ById(options.GetProperty("type").GetString())!)
        {
            Settings = settings, Wind = _ => wind, TypedWind = _ => Value(options, "typedWind"), Payload = Value(options, "payloadFactor"), BatteryFactor = Value(options, "batteryFactor") ?? 1
        };
    }

    private static readonly Dictionary<FlightState, string> Names = new()
    {
        [FlightState.Unknown] = "unknown", [FlightState.Failure] = "failure", [FlightState.Red] = "red", [FlightState.NoReturn] = "noreturn", [FlightState.NoData] = "nodata",
        [FlightState.Home] = "home", [FlightState.Near] = "near", [FlightState.Yellow] = "yellow", [FlightState.Ok] = "ok"
    };

    public static TheoryData<string> CaseNames() => new(Golden.GetProperty("cases").EnumerateArray().Select(item => item.GetProperty("name").GetString()!));

    [Theory]
    [MemberData(nameof(CaseNames))]
    public void Flights_give_the_same_values(string name)
    {
        var golden = Golden.GetProperty("cases").EnumerateArray().Single(item => item.GetProperty("name").GetString() == name);
        var options = Options(golden.GetProperty("options"));
        var cleaned = Telemetry.Clean(golden.GetProperty("rows").EnumerateArray().Select(Row));
        Assert.Equal(golden.GetProperty("cleaned").GetInt32(), cleaned.Count);
        var flights = Telemetry.SplitFlights(cleaned);
        var expectedFlights = golden.GetProperty("flights").EnumerateArray().ToList();
        Assert.Equal(expectedFlights.Count, flights.Count);
        foreach (var (expected, flight) in expectedFlights.Zip(flights))
        {
            Assert.Equal(expected.GetProperty("count").GetInt32(), flight.Samples.Count);
            Assert.Equal(expected.GetProperty("ground").GetInt32(), flight.Ground.Count);
            Assert.Equal(expected.GetProperty("landed").GetBoolean(), flight.Landed);
            Assert.Equal(expected.GetProperty("ended").GetBoolean(), flight.Ended);
            var home = Telemetry.FindHome(flight.Ground, flight.Samples);
            var expectedHome = expected.GetProperty("home");
            Assert.Equal(expectedHome.ValueKind == JsonValueKind.Null, home is null);
            if (home is { } point) Assert.True(point.DistanceTo(Point(expectedHome)) < Tolerance);

            var (tracker, results) = Replay.Follow(flight, options);
            var rows = expected.GetProperty("results").EnumerateArray().ToList();
            Assert.Equal(rows.Count, results.Count);
            foreach (var (row, result) in rows.Zip(results))
            {
                var at = $"t = {result.Time - results[0].Time}";
                Assert.True(row[1].GetString() == Names[result.State], $"{at}: {row[1]} expected, {result.State} calculated");
                Same(Value(row[0]), result.Time, at);
                if (result.State == FlightState.Unknown) continue;
                Same(Value(row[2]), result.Arrival, $"{at} arrival");
                Same(Value(row[3]), result.TurnIn, $"{at} turn in");
                Same(Value(row[4]), result.TurnDistance, $"{at} turn distance");
                Same(Value(row[5]), result.Percent, $"{at} percent");
                Same(Value(row[6]), result.Distance, $"{at} distance");
                if (result.State != FlightState.Failure) Same(Value(row[7]), result.Headwind, $"{at} headwind");
                Same(Value(row[8]), result.Consumption, $"{at} consumption");
                Same(Value(row[9]), result.Floor, $"{at} floor");
                Same(Value(row[10]), result.Age, $"{at} age");
                if (result.State != FlightState.Failure) Same(Value(row[11]), result.Burn, $"{at} burn");
            }
            Same(expected.GetProperty("expected").GetDouble(), tracker.ExpectedPoints, "expected points");
            var lost = tracker.Status(results[^1].Time + 45);
            Assert.Equal(expected.GetProperty("lost")[0].GetString(), Names[lost.State]);
            if (lost.State != FlightState.Unknown) Same(Value(expected.GetProperty("lost")[1]), lost.Arrival, "arrival without data");

            var middle = results[expected.GetProperty("mid").GetInt32()];
            var earlier = Replay.Follow(flight, options, middle.Time).Tracker;
            // Since then the line also stays while a drone flies towards home and its consumption is not measured yet
            if (middle is not { State: FlightState.Home, Arrival: null })
            {
                SameLine(expected.GetProperty("line"), earlier.Border(middle));
                SameLine(expected.GetProperty("zone"), earlier.Border(middle, 36, 120));
            }
            // Since then the wind from the controller and the weakness of the battery count after the landing, too
            var sameBasis = options.TypedWind(0) is null && options.BatteryFactor == 1;
            SameSummary(expected.GetProperty("analysis"), Evaluation.Analyse(flight, options), sameBasis);
        }
    }

    private static void SameLine(JsonElement expected, IReadOnlyList<Vec>? line)
    {
        Assert.Equal(expected.ValueKind == JsonValueKind.Null, line is null);
        if (line is null) return;
        Assert.Equal(expected.GetArrayLength(), line.Count);
        foreach (var (a, b) in expected.EnumerateArray().Zip(line)) Assert.True(Point(a).DistanceTo(b) < 0.001);
    }

    private static void SameSummary(JsonElement expected, FlightSummary summary, bool sameBasis)
    {
        Same(Value(expected, "t"), summary.Time, "begin");
        Same(Value(expected, "minutes"), summary.Minutes, "minutes");
        Same(Value(expected, "from"), summary.From, "from");
        Same(Value(expected, "to"), summary.To, "to");
        Same(Value(expected, "farthest"), summary.Farthest, "farthest");
        Same(Value(expected, "factor"), summary.Factor, "factor");
        var red = expected.GetProperty("red");
        Assert.Equal(red.ValueKind == JsonValueKind.Null, summary.Red is null);
        if (summary.Red is not null)
        {
            Same(Value(red, "percent"), summary.Red.Percent, "red percent");
            Same(Value(red, "distance"), summary.Red.Distance, "red distance");
        }
        var legs = expected.GetProperty("legs").EnumerateArray().ToList();
        Assert.Equal(legs.Count, summary.WaysHome.Count);
        foreach (var (leg, way) in legs.Zip(summary.WaysHome))
        {
            Same(Value(leg, "t"), way.Time, "way home");
            Same(Value(leg, "distance"), way.Distance, "way home distance");
            Assert.Equal(leg.GetProperty("arrived").GetBoolean(), way.Arrived);
            Assert.Equal(leg.TryGetProperty("unjudged", out _), way.Unjudged);
            if (way.Unjudged) continue;
            Same(Value(leg, "speed"), way.Speed, "way home speed");
            Same(Value(leg, "used"), way.Used, "way home used");
            Same(Value(leg, "pause"), way.Pause, "way home pause");
            Same(Value(leg, "headwind"), way.Headwind, "way home headwind");
            Same(Value(leg, "expected"), way.Expected, "way home expected");
            if (sameBasis)
            {
                Same(Value(leg, "cautious"), way.Cautious, "way home cautious");
                Same(Value(leg, "excess"), way.Excess, "way home excess");
            }
            Assert.Equal(leg.GetProperty("windKnown").GetBoolean(), way.WindKnown);
        }
    }

    [Fact]
    public void Simulated_flights_are_the_same()
    {
        foreach (var expected in Golden.GetProperty("sim").EnumerateArray())
        {
            var flight = Scenario.All.Single(item => item.Id == expected.GetProperty("id").GetString()).Fly();
            Assert.Equal(expected.GetProperty("count").GetInt32(), flight.Samples.Count);
            Assert.Equal(expected.GetProperty("landed").GetBoolean(), flight.Landed);
            Same(Value(expected, "end"), flight.Percent, "battery at the end");
            foreach (var (row, i) in expected.GetProperty("rows").EnumerateArray().Select((row, i) => (row, i)))
            {
                var (a, b) = (Row(row), flight.Samples[25 * i]);
                Assert.Equal((a.Percent, a.Remaining, a.Height, a.HomeDistance), (b.Percent, b.Remaining, b.Height, b.HomeDistance));
                Assert.True(a.Position!.Value.DistanceTo(b.Position!.Value) < 0.002);
            }
        }
    }

    [Fact]
    public void Forecast_gives_the_same_wind()
    {
        var golden = Golden.GetProperty("forecast");
        var source = golden.GetProperty("source");
        var forecast = new Forecast(source.GetProperty("run").GetDouble(), source.GetProperty("points").EnumerateArray().Select(point =>
        {
            return new ForecastPoint(point.GetProperty("time").EnumerateArray().Select(value => value.GetDouble()).ToList(), List("temperature"), List("pressure"),
                List("speed80"), List("from80"), List("speed120"), List("from120"), List("speed180"), List("from180"));

            List<double?> List(string name) => point.GetProperty(name).EnumerateArray().Select(Value).ToList();
        }).ToList());
        foreach (var expected in golden.GetProperty("results").EnumerateArray())
        {
            var wind = forecast.At(expected.GetProperty("t").GetDouble(), expected.GetProperty("h").GetDouble());
            var known = ReadWind(expected.GetProperty("w"));
            Assert.Equal(known is null, wind is null);
            if (known is null) continue;
            Same(known.AgeHours, wind!.AgeHours, "age");
            Same(known.Temperature, wind.Temperature, "temperature");
            Same(known.Pressure, wind.Pressure, "pressure");
            Assert.Equal(known.Vectors.Count, wind.Vectors.Count);
            Assert.All(known.Vectors.Zip(wind.Vectors), pair => Assert.True(pair.First.DistanceTo(pair.Second) < Tolerance));
        }
    }

    [Fact]
    public void Batteries_are_compared_and_assigned_the_same_way()
    {
        var batteries = Golden.GetProperty("batteries");
        var flights = batteries.GetProperty("list").EnumerateArray().Select(item => new BatteryFlight
        {
            Time = Value(item, "t")!.Value, Minutes = 0, From = 0, To = 0, Battery = (long)Value(item, "battery")!, Factor = Value(item, "factor")
        });
        var compared = Batteries.Compare(flights);
        foreach (var expected in batteries.GetProperty("result").EnumerateArray())
        {
            var result = compared[expected[0].GetInt64()];
            Same(Value(expected[1], "flights"), result.Flights, "flights");
            Same(Value(expected[1], "more"), result.More, "more");
            Same(Value(expected[1], "uncertain"), result.Uncertain, "uncertain");
            Assert.Equal(expected[1].GetProperty("weak").GetBoolean(), result.Weak);
        }

        var assign = Golden.GetProperty("assign");
        var flown = assign.GetProperty("flights").EnumerateArray().Select(item => new BatteryFlight
        {
            Time = Value(item, "t")!.Value, Minutes = Value(item, "minutes")!.Value, From = Value(item, "from")!.Value, To = Value(item, "to")!.Value,
            Fixed = item.GetProperty("fixed").GetBoolean(), Battery = (long?)Value(item, "battery")
        }).ToList();
        Batteries.Assign(flown, assign.GetProperty("uses").EnumerateArray().Select(use => new BatteryUse(Value(use, "t")!.Value, (long)Value(use, "battery")!)).ToList());
        Assert.Equal(assign.GetProperty("result").EnumerateArray().Select(value => (long?)Value(value)), flown.Select(flight => flight.Battery));
    }

    [Fact]
    public void Formulas_give_the_same_values()
    {
        foreach (var row in Golden.GetProperty("power").EnumerateArray())
            Same(Value(row[3]), Aircraft.ById(row[0].GetString())!.Power(row[1].GetDouble(), row[2].GetDouble()), "power");
        foreach (var row in Golden.GetProperty("points").EnumerateArray())
        {
            var type = Aircraft.ById(row[0].GetString())!;
            Same(Value(row[2]), type.ToPoints(row[1].GetDouble()), "points");
            Same(Value(row[3]), type.ToPercent(row[1].GetDouble()), "percent");
        }
        foreach (var row in Golden.GetProperty("ratio").EnumerateArray())
            Same(Value(row[2]), Way.AgainstWithRatio(Aircraft.ById(row[0].GetString())!, row[1].GetDouble()), "ratio");
    }
}
