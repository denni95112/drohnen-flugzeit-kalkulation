using System.Diagnostics;
using System.Runtime.InteropServices;

namespace FlightTime.Server;

/// <summary>
/// Time of UAV-BOS, seconds since 1970. The age of the data is measured with it, and the clock of a small server in a vehicle
/// can be days off after the start. When the system clock is set later, nothing may jump here: only the answers of UAV-BOS
/// correct this one.
/// </summary>
public sealed partial class Clock
{
    private readonly Lock gate = new();
    private double time;
    private double steadyThen;

    public Clock() => Set(Seconds(DateTimeOffset.UtcNow));

    /// <summary>
    /// Seconds of a clock that nobody can set and that goes on while the computer sleeps. For all intervals: with the other one
    /// a correction by hours would stop everything for hours.
    /// </summary>
    public static double Steady
    {
        get
        {
            // The usual steady clock of Linux stops during sleep, on Windows it does not
            if (OperatingSystem.IsLinux() && GetTime(BootTime, out var now) == 0) return now.Seconds + now.Nanoseconds / 1e9;
            return Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
        }
    }

    private const int BootTime = 7;

    [StructLayout(LayoutKind.Sequential)]
    private struct TimeSpec
    {
        public nint Seconds;
        public nint Nanoseconds;
    }

    [LibraryImport("libc", EntryPoint = "clock_gettime")]
    private static partial int GetTime(int clock, out TimeSpec time);

    private double Read() => time + Steady - steadyThen;

    public double Now
    {
        get { lock (gate) return Read(); }
    }

    private void Set(double now)
    {
        time = now;
        steadyThen = Steady;
    }

    /// <param name="date">Header of an answer that just arrived, whole seconds.</param>
    /// <param name="duration">How long the request took.</param>
    public void Observe(DateTimeOffset date, TimeSpan duration)
    {
        lock (gate)
        {
            var earliest = Seconds(date);
            var latest = earliest + 1 + duration.TotalSeconds;
            Set(Math.Clamp(Read(), earliest, latest));
        }
    }

    public static double Seconds(DateTimeOffset time) => time.ToUnixTimeMilliseconds() / 1000.0;

    public static DateTimeOffset Date(double seconds) => DateTimeOffset.FromUnixTimeMilliseconds((long)(seconds * 1000));

    private static readonly TimeZoneInfo Germany = FindZone();

    private static TimeZoneInfo FindZone()
    {
        foreach (var id in new[] { "Europe/Berlin", "W. Europe Standard Time" })
            if (TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone)) return zone;
        return TimeZoneInfo.Local;
    }

    public static string TimeOfDay(double seconds) => TimeZoneInfo.ConvertTime(Date(seconds), Germany).ToString("HH:mm");

    public static string Day(double seconds) => TimeZoneInfo.ConvertTime(Date(seconds), Germany).ToString("dd.MM.yyyy");
}
