namespace FlightTime.Core.Tests;

internal static class Helpers
{
    public static Wind WindOf(double speed, double from, double age = 2, double? temperature = 15) => new([Wind.Vector(speed, from)], age, temperature);

    public static TrackerOptions Known(Aircraft type, Wind? wind = null) => new(type) { Wind = _ => wind };

    /// <summary>The newest flight of these samples.</summary>
    public static Flight FlightOf(IEnumerable<Sample> samples) => Telemetry.SplitFlights(Telemetry.Clean(samples))[^1];

    /// <summary>The drone hovers at this point for a minute.</summary>
    public static (FlightTracker Tracker, FlightStatus Status) Hovering(Vec point, double percent, TrackerOptions options)
    {
        var tracker = new FlightTracker(options) { Home = Vec.Zero };
        tracker.Add(Enumerable.Range(0, 31).Select(i => new Sample(2 * i, percent, percent * 20, point, 60, point.Length)));
        return (tracker, tracker.Status(60));
    }

    public static double Arrival(Vec point, double percent, TrackerOptions options) => Hovering(point, percent, options).Status.Arrival!.Value;

    public static List<FlightStatus> Follow(IEnumerable<Sample> samples, TrackerOptions options) => Replay.Follow(FlightOf(samples), options).Results;
}
