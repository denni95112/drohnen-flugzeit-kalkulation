namespace FlightTime.Server.Tests;

public class ClockTests
{
    [Fact]
    public void Follows_the_time_of_uav_bos()
    {
        var clock = new Clock();
        var hour = DateTimeOffset.UtcNow.AddHours(3);
        var whole = new DateTimeOffset(hour.Ticks - hour.Ticks % TimeSpan.TicksPerSecond, TimeSpan.Zero);
        clock.Observe(whole, TimeSpan.FromSeconds(0.2));
        Assert.InRange(clock.Now - Clock.Seconds(whole), 0, 1.3);
        clock.Observe(whole.AddHours(-5), TimeSpan.FromSeconds(0.2));
        // From above it is the latest possible time: data must not look younger than they are
        Assert.InRange(clock.Now - Clock.Seconds(whole.AddHours(-5)), 1.1, 1.4);
    }

    [Fact]
    public void Shows_german_time_in_summer_and_winter()
    {
        Assert.Equal("14:30", Clock.TimeOfDay(Clock.Seconds(new(2026, 7, 1, 12, 30, 0, TimeSpan.Zero))));
        Assert.Equal("13:30", Clock.TimeOfDay(Clock.Seconds(new(2026, 12, 1, 12, 30, 0, TimeSpan.Zero))));
    }
}
