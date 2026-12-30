// Replays real flights from a private folder and prints only totals, no positions and no dates:
//   dotnet run --project tools/Replay -- <folder> [--without]
// The folder must stay outside of the repository. It holds answers of UAV-BOS: devices.json (list), telemetry2.json
// ({ flight: [samples] }) and icon.json (archived forecast per "latitude,longitude,day"). --without ignores the values
// measured by the drone (wind, need for the way home, single batteries).
using System.Globalization;
using System.Text.Json;
using FlightTime.Core;
using FlightTime.Server;

var folder = args[0];
var without = args.Contains("--without");
JsonElement Read(string name) => JsonDocument.Parse(File.ReadAllBytes(Path.Combine(folder, name))).RootElement;
var types = Read("devices.json").EnumerateArray().ToDictionary(device => device.Text("serial_number")!, device => Aircraft.ByModel(device.At("model").Text("name")));
var archive = Read("icon.json").EnumerateObject().ToDictionary(entry => entry.Name, entry => entry.Value);

Wind? Forecast(GeoPoint place, double time)
{
    var date = Clock.Date(time).UtcDateTime;
    var hours = archive.Where(entry => entry.Key.EndsWith(date.ToString("yyyy-MM-dd")) && entry.Key.Split(',') is [var a, var b, _]
        && Math.Abs(double.Parse(a, CultureInfo.InvariantCulture) - place.Latitude) < 0.12 && Math.Abs(double.Parse(b, CultureInfo.InvariantCulture) - place.Longitude) < 0.12).Select(entry => entry.Value).FirstOrDefault();
    if (hours.ValueKind == JsonValueKind.Undefined) return null;
    double? Value(string name, int hour) => hours.At(name)[hour] is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;
    var vectors = from height in new[] { 80, 120 } from hour in new[] { date.Hour, Math.Min(23, date.Hour + 1) }
        let speed = Value($"wind_speed_{height}m", hour) where speed is not null select Wind.Vector(speed.Value, Value($"wind_direction_{height}m", hour)!.Value);
    return new(vectors.ToList(), 3, Value("temperature_2m", date.Hour));
}

var flights = 0;
foreach (var device in Read("telemetry2.json").EnumerateObject().SelectMany(entry => entry.Value.EnumerateArray()).GroupBy(sample => sample.Text("serial_number")!))
{
    if (types.GetValueOrDefault(device.Key) is not { } type) continue;
    var rows = device.Select(UavBos.Read).OfType<RawSample>().DistinctBy(row => row.Time).OrderBy(row => row.Time).ToList();
    var reference = rows.First(row => row.Place is not null).Place!.Value;
    foreach (var flight in Telemetry.SplitFlights(Telemetry.Clean(rows.Select(row => row.ToSample(reference)).Select(sample => without ? sample with { Measured = null } : sample))))
    {
        if (flight.Samples.Count < 40) continue;
        var place = flight.Samples.FirstOrDefault(sample => sample.Position is not null)?.Position is { } point ? reference.Move(point) : reference;
        var options = new TrackerOptions(type) { Wind = time => Forecast(place, time) };
        var results = Replay.Follow(flight, options).Results;
        var summary = Evaluation.Analyse(flight, options);
        var alarms = results.Where(result => result.State is FlightState.Red or FlightState.NoReturn or FlightState.Failure).ToList();
        var red = alarms.FirstOrDefault();
        Console.WriteLine($"{++flights,3} {type.Id,-5} {summary.Minutes,5:F1} min  {summary.From:F0} -> {summary.To:F0} %  bis {summary.Farthest,5:F0} m  Faktor {summary.Factor,5:F2}  "
            + (red is null ? "kein Alarm" : $"{red.State} bei {red.Percent:F0} %, {red.Distance:F0} m, Zuhause noch {red.Arrival:F0} %, {alarms.Count}x")
            + string.Concat(summary.WaysHome.Select(way => $" | Heimweg {way.Distance:F0} m: verbraucht {way.Used:F0}, erwartet {way.Expected:F0}, vorsichtig {way.Cautious:F0}, Drohne {way.Drone:F0}")));
    }
}
