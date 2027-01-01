namespace FlightTime.Core.Tests;

using static Helpers;

/// <summary>The rule for everything: an input may only shorten the range, and red stays until it is measured that all is well.</summary>
public class TrackerTests
{
    private static Scenario Demo(string id) => Scenario.All.Single(item => item.Id == id);
    private static TrackerOptions Options(Scenario scenario) => Known(scenario.Type, scenario.Known);
    private static Level LevelOf(FlightStatus status) => Words.Describe(status).Level;

    [Fact]
    public void No_input_makes_the_range_larger()
    {
        var point = new Vec(2500, 500);
        foreach (var type in Aircraft.All)
        {
            var known = new Wind([new(2, -1)], 1, 15);
            var usual = Known(type, known);
            var basis = Arrival(point, 85, usual);
            Assert.True(Arrival(point, 85, usual with { TypedWind = _ => 12 }) < basis);
            Assert.Equal(basis, Arrival(point, 85, usual with { TypedWind = _ => 1 }));
            Assert.True(Arrival(point, 85, usual with { BatteryFactor = 1.2 }) < basis);
            Assert.Equal(basis, Arrival(point, 85, usual with { BatteryFactor = 0.8 }));
            Assert.True(Arrival(point, 85, usual with { Wind = _ => known with { Temperature = 35 } }) <= basis + 0.01);
            Assert.True(Arrival(point, 85, usual with { Wind = _ => known with { Temperature = -10 } }) < basis);
            Assert.True(Arrival(point, 84, usual) < basis);
            Assert.True(Arrival(point, 85, usual with { Wind = _ => null }) < basis);
            Assert.True(Arrival(new(2600, 520), 85, usual) < basis);
        }
    }

    [Fact]
    public void A_forecast_that_gets_old_or_lost_never_helps()
    {
        foreach (var type in Aircraft.All)
        foreach (var temperature in new[] { -5, 3, 12 })
        foreach (var speed in new[] { 2, 8 })
        {
            var last = double.PositiveInfinity;
            foreach (var age in new[] { 1, 8, 20, 25, 60 })
            {
                var status = Hovering(new(0, 1800), 85, Known(type, WindOf(speed, 180, age, temperature))).Status;
                Assert.True(status.Arrival - status.Floor <= last + 1e-9, $"{type.Id} {temperature} C {speed} m/s {age} h");
                last = status.Arrival!.Value - status.Floor;
            }
            Assert.True(HomeConditions.For(type, new(), null, null).Floor >= HomeConditions.For(type, new(), WindOf(speed, 180, temperature: temperature), null).Floor);
        }
    }

    [Fact]
    public void Line_and_alarm_belong_together()
    {
        foreach (var type in Aircraft.All)
        {
            var here = new Vec(1500, -700);
            var options = Known(type, WindOf(6, 290, 1, 12));
            var (tracker, status) = Hovering(here, 90, options);
            var line = tracker.Border(status)!;
            Assert.Equal(72, line.Count);
            Assert.All(line, point => Assert.InRange(point.Length, 200, 15000));
            // The drone is inside
            for (var k = 0; k < line.Count; k++)
            {
                var (a, b) = (line[k], line[(k + 1) % line.Count]);
                Assert.True((b.X - a.X) * (here.Y - a.Y) - (b.Y - a.Y) * (here.X - a.X) < 0);
            }
            // At the line, with the battery it costs to get there, the value is at the reserve
            var edge = line.MinBy(point => point.DistanceTo(here));
            Assert.True(Arrival(edge * 1.05, 90, options) < status.Floor + edge.DistanceTo(here) * 0.012);
            // A line that counts for two minutes lies inside of the one for now
            var later = tracker.Border(status, 72, 120)!;
            Assert.All(line.Zip(later), pair => Assert.True(pair.Second.Length < pair.First.Length));
        }
    }

    [Fact]
    public void The_line_stays_on_every_leg_of_a_search()
    {
        var scenario = Demo("search");
        var steps = new List<(FlightStatus Status, bool HasLine)>();
        Replay.Follow(FlightOf(scenario.Fly().Samples), Options(scenario), null, (tracker, status) => steps.Add((status, tracker.Border(status) is not null)));
        Assert.Contains(steps, step => step.Status is { State: FlightState.Home, Arrival: null });
        Assert.All(steps.Where(step => step.Status is { State: FlightState.Home, Arrival: null }), step => Assert.True(step.HasLine));
    }

    [Fact]
    public void Without_wind_the_line_is_a_circle_around_home()
    {
        var (tracker, status) = Hovering(new(0, 0.5), 90, Known(Aircraft.M30T, WindOf(0, 0, 1)));
        var radii = tracker.Border(status)!.Select(point => point.Length).ToList();
        Assert.True(radii.Max() - radii.Min() < 15);
    }

    [Fact]
    public void Late_samples_of_a_burst_are_dropped()
    {
        var flight = Simulation.Fly(new(Aircraft.M30T) { Seed = 3 }, Simulation.Route([new(new(2000, 0), Hold: 60)]));
        var cleaned = Telemetry.Clean(Faults.Gap(flight.Samples, 100, 60));
        foreach (var (a, b) in cleaned.Zip(cleaned.Skip(1)))
        {
            Assert.True(b.Time - a.Time > 1);
            Assert.True(a.Position!.Value.DistanceTo(b.Position!.Value) / (b.Time - a.Time) < 25);
        }
    }

    [Fact]
    public void A_battery_change_starts_a_new_flight()
    {
        var one = Simulation.Fly(new(Aircraft.M4T) { Percent = 60 }, Simulation.Route([new(new(300, 0), Hold: 60)])).Samples;
        var two = Simulation.Fly(new(Aircraft.M4T) { Percent = 98, Seed = 2, Start = one[^1].Time + 20 }, Simulation.Route([new(new(300, 0), Hold: 60)])).Samples;
        var flights = Telemetry.SplitFlights(Telemetry.Clean(one.Concat(two)));
        Assert.Equal(2, flights.Count);
        Assert.True(flights[0].Ended);
        Assert.True(flights[1].Samples[0].Percent > 90);
    }

    [Fact]
    public void Take_off_point_is_found_corrected_or_unknown()
    {
        var samples = Simulation.Fly(new(Aircraft.M30T) { Seed = 5 }, Simulation.Route([new(new(900, 900), Hold: 60)])).Samples;
        var flight = FlightOf(samples);
        Assert.True(Telemetry.FindHome(flight.Ground, flight.Samples)!.Value.Length < 5);
        // Wrong position on the ground before the take-off
        Assert.True(Telemetry.FindHome(flight.Ground.Select(sample => sample with { Position = new(400, 0) }).ToList(), flight.Samples)!.Value.Length < 60);
        // Seen for the first time far away: only the reported distance is known, that is enough for a value
        var late = FlightOf(samples.Where(sample => sample.Time >= samples[0].Time + 100));
        var last = Replay.Follow(new() { Ground = [], Samples = late.Samples.Take(20).ToList() }, Known(Aircraft.M30T)).Results[^1];
        Assert.True(last.Distance > 500 && last.Arrival is not null);
    }

    [Fact]
    public void A_failed_battery_is_noticed_and_stays()
    {
        var scenario = Demo("battery");
        var samples = scenario.Fly().Samples;
        var results = Follow(samples, Options(scenario));
        Assert.True(results.First(result => result.State == FlightState.Failure).Time - samples[0].Time < 280);
        Assert.Equal(FlightState.Failure, results[^1].State);
        // Also if it fails while no data come
        foreach (var (from, to) in new[] { (250, 270), (230, 290), (200, 320) })
            Assert.Contains(Follow(samples.Where(sample => sample.Time < samples[0].Time + from || sample.Time > samples[0].Time + to), Options(scenario)), result => result.State == FlightState.Failure);
        // A gap alone is no failure
        var healthy = Simulation.Fly(new(Aircraft.M30T) { Wind = Wind.Vector(9, 270), Consumption = 1.3, Seed = 9 }, Simulation.Route([new(new(2500, 0), Hold: 120)])).Samples;
        Assert.DoesNotContain(Follow(healthy.Where(sample => sample.Time < healthy[0].Time + 150 || sample.Time > healthy[0].Time + 330), Known(Aircraft.M30T, WindOf(9, 270))), result => result.State == FlightState.Failure);
    }

    [Fact]
    public void Red_stays_without_data_and_the_loss_is_announced()
    {
        var scenario = Demo("tailwind");
        var flight = FlightOf(scenario.Fly().Samples);
        var red = Replay.Follow(flight, Options(scenario)).Results.First(result => result.State == FlightState.Red);
        FlightTracker Until(double time) => Replay.Follow(new() { Ground = flight.Ground, Samples = flight.Samples.Where(sample => sample.Time <= time).ToList() }, Options(scenario)).Tracker;
        Assert.Equal(FlightState.Red, Until(red.Time).Status(red.Time + 90).State);
        var lost = Until(red.Time - 60).Status(red.Time - 29);
        Assert.True(lost.State == FlightState.Red || lost is { State: FlightState.NoData, TurnBack: true });
    }

    [Fact]
    public void Red_stays_when_the_position_is_lost()
    {
        var scenario = Demo("tailwind");
        var samples = scenario.Fly().Samples;
        var first = samples[0].Time;
        var last = Follow(samples.Where(sample => sample.Time < first + 390).Select(sample => sample.Time > first + 330 ? sample with { Position = null, HomeDistance = null } : sample), Options(scenario))[^1];
        Assert.Equal(FlightState.Red, last.State);
        Assert.True(last.Age > 30);
    }

    [Fact]
    public void Following_a_part_gives_the_same_values()
    {
        var scenario = Demo("tailwind");
        var flight = FlightOf(scenario.Fly().Samples);
        var whole = Replay.Follow(flight, Options(scenario)).Results;
        var part = Replay.Follow(flight, Options(scenario), whole[25].Time).Results;
        Assert.Equal((whole[25].Arrival, whole[25].State), (part[25].Arrival, part[25].State));
    }

    [Fact]
    public void A_search_leg_towards_home_does_not_delete_the_red()
    {
        var flight = Simulation.Fly(new(Aircraft.M30T) { Wind = Wind.Vector(8, 270), Seed = 5 }, state =>
            new(state.Time < 200 ? new(2400, 0) : Math.Floor((state.Time - 200) / 60) % 2 == 1 ? new(2000, 0) : new(2750, 0), 12));
        var results = Follow(flight.Samples, Known(Aircraft.M30T, WindOf(8, 270)));
        var after = results.SkipWhile(result => result.State != FlightState.Red).ToList();
        Assert.NotEmpty(after);
        Assert.DoesNotContain(after, result => result is { State: FlightState.Home, Arrival: null });
        // Calm only with a measured value
        Assert.All(after.Where(result => result.Distance > 700 && result.State != FlightState.Home), result => Assert.NotEqual(Level.Normal, LevelOf(result)));
    }

    [Fact]
    public void After_a_gap_on_the_way_home_nothing_old_is_shown()
    {
        var samples = Simulation.Fly(new(Aircraft.M30T) { Seed = 6 }, state => new(state.Time is >= 160 and < 200 ? Vec.Zero : new(state.Time < 160 ? 2500 : 4000, 0), 14)).Samples;
        var first = samples[0].Time;
        var results = Follow(samples.Where(sample => sample.Time < first + 225 || (sample.Time > first + 290 && sample.Time < first + 330)), Known(Aircraft.M30T, WindOf(0, 0)));
        Assert.DoesNotContain(results, result => result.Time > first + 300 && result.State == FlightState.Home);
    }

    [Theory]
    [InlineData(1.5)]
    [InlineData(-4.0)]
    [InlineData(null)]
    public void Lower_than_the_take_off_point_or_without_a_height_is_not_landed(double? height)
    {
        var scenario = Demo("tailwind");
        var samples = scenario.Fly().Samples;
        var first = samples[0].Time;
        var flight = FlightOf(samples.Where(sample => sample.Time <= first + 400).Select(sample => sample.Time > first + 292 && sample.HomeDistance > 300 ? sample with { Height = height } : sample));
        Assert.False(flight.Ended || flight.Landed);
        Assert.Equal(FlightState.Red, Replay.Follow(flight, Options(scenario)).Results[^1].State);
    }

    [Theory]
    [InlineData(1.0)]
    [InlineData(-3.0)]
    [InlineData(null)]
    public void Low_near_the_start_with_running_motors_is_not_landed(double? height)
    {
        // Take-off from a dike: a minute and a half at its foot, then out over the water without ever climbing
        var flight = Simulation.Fly(new(Aircraft.M30T) { Percent = 90, Wind = Wind.Vector(8, 300) }, state => state.Time < 110 ? new() : new(new(6000, -3500), 14));
        var first = flight.Samples[0].Time;
        var samples = flight.Samples.Select(sample => sample.Time < first + 30 ? sample : sample with { Height = sample.Time < first + 50 ? 5 : height, Remaining = sample.Remaining ?? 900 });
        var results = Follow(samples.Where(sample => sample.Time < first + 520), Known(Aircraft.M30T, WindOf(8, 300)));
        Assert.Contains(results, result => result.State is FlightState.Red or FlightState.NoReturn);
        Assert.NotEqual(Level.Normal, LevelOf(results[^1]));
    }

    [Fact]
    public void Landing_somewhere_else_ends_the_flight_when_the_motors_are_off()
    {
        var samples = Simulation.Fly(new(Aircraft.M30T) { Seed = 3 }, state => state.Distance < 895 ? new(new(900, 0)) : new(Land: true)).Samples;
        Assert.True(FlightOf(samples).Landed);
        // On a dike 6 m higher than the take-off point it is noticed after half a minute
        var higher = samples.Select(sample => sample.HomeDistance > 850 ? sample with { Height = sample.Height + 6 } : sample).ToList();
        Assert.True(FlightOf(higher.Concat(Enumerable.Range(1, 10).Select(i => higher[^1] with { Time = higher[^1].Time + 2 * i }))).Landed);
        // An almost empty battery also reports no remaining time, but in the air
        Assert.False(FlightOf(samples.Select(sample => sample.Height < 3 && sample.HomeDistance > 500 ? sample with { Percent = 8 } : sample)).Landed);
    }

    [Fact]
    public void Taking_off_somewhere_else_moves_the_home_point()
    {
        // 2 km away landed and started again within the minute, so that it is one flight for us
        var samples = Simulation.Fly(new(Aircraft.M30T) { Seed = 3 }, state => state.Time < 170 ? new(new(2000, 0)) : new(new(2000, 2500), 12)).Samples;
        var again = samples.FindIndex(sample => sample.Position!.Value.X > 1999);
        var moved = samples.Select((sample, i) => i < again ? sample : sample with { HomeDistance = sample.Position!.Value.DistanceTo(new(2000, 0)) })
            .Select((sample, i) => i >= again - 8 && i <= again + 1 ? sample with { Height = 0, Remaining = null } : sample).ToList();
        var flight = FlightOf(moved.Take(again + 40));
        Assert.True(Telemetry.FindHome(flight.Ground, flight.Samples)!.Value.DistanceTo(new(2000, 0)) < 30);
        var last = Replay.Follow(flight, Known(Aircraft.M30T, WindOf(3, 180))).Results[^1];
        Assert.NotEqual(FlightState.Home, last.State);
        Assert.Equal(moved[again + 39].HomeDistance!.Value, last.Distance!.Value, 40.0);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    public void A_reported_distance_of_0_far_away_is_a_wrong_value(double speed)
    {
        var samples = Simulation.Fly(new(Aircraft.M30T) { Percent = 88, Wind = Wind.Vector(8, 300) }, state => state.Time < 300 ? new(new(2600, -1500), 14) : new(new(6000, -3500), speed)).Samples;
        var first = samples[0].Time;
        var results = Follow(samples.Where(sample => sample.Time < first + 380).Select(sample => sample.Time > first + 320 ? sample with { HomeDistance = 0 } : sample), Known(Aircraft.M30T, WindOf(8, 300)));
        Assert.Equal(FlightState.Red, results[^1].State);
        Assert.True(results[^1].Distance > 2700);
    }

    [Fact]
    public void After_a_long_gap_the_flight_goes_on()
    {
        var samples = Simulation.Fly(new(Aircraft.M30T) { Seed = 4 }, state => new(new(900, 0))).Samples;
        var first = samples[0].Time;
        var failed = Faults.Battery(samples.Take(500).ToList(), 150, 0.75).Where(sample => sample.Time < first + 200 || sample.Time > first + 515).ToList();
        var flights = Telemetry.SplitFlights(Telemetry.Clean(failed));
        Assert.Single(flights);
        Assert.Equal(FlightState.Failure, Follow(failed, Known(Aircraft.M30T, WindOf(3, 90)))[^1].State);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    public void One_wrong_battery_value_is_no_failure(double wrong)
    {
        var samples = Simulation.Fly(new(Aircraft.M30T) { Seed = 4 }, Simulation.Route([new(new(900, 0), Hold: 200)])).Samples;
        var results = Follow(samples.Select((sample, i) => i == 90 ? sample with { Percent = wrong } : sample), Known(Aircraft.M30T, WindOf(3, 90)));
        Assert.DoesNotContain(results, result => result.State is FlightState.Failure or FlightState.Red);
        results = Follow(samples.Select((sample, i) => i is 90 or 91 or 92 ? sample with { Percent = wrong + i - 90 } : sample), Known(Aircraft.M30T, WindOf(3, 90)));
        Assert.DoesNotContain(results, result => result.State is FlightState.Failure or FlightState.Red);
    }

    [Fact]
    public void Red_survives_a_calmer_forecast_until_there_are_five_points_of_reserve()
    {
        var scenario = Demo("tailwind");
        var flight = FlightOf(scenario.Fly().Samples);
        var red = Replay.Follow(flight, Options(scenario)).Results.First(result => result.State == FlightState.Red).Time;
        var before = Replay.Follow(flight, Options(scenario), red).Tracker;
        foreach (var (speed, state) in new[] { (7.6, FlightState.Red), (2.0, FlightState.Ok) })
        {
            var calm = Known(scenario.Type, WindOf(speed, 300, temperature: 12));
            var anew = Replay.Follow(flight, calm, red).Tracker;
            Assert.NotEqual(FlightState.Red, Replay.Follow(flight, calm, red).Results[^1].State);
            anew.KeepRed(before);
            Assert.Equal(state == FlightState.Red, anew.Status(red).State == FlightState.Red);
        }
    }

    private static FlightStatus With(Measured? measured, Func<Vec, Vec>? place = null, Wind? forecast = null, double percent = 80)
    {
        var tracker = new FlightTracker(Known(Aircraft.M30T, forecast ?? WindOf(4, 90, temperature: 12))) { Home = Vec.Zero };
        var at = (place ?? (point => point))(new(0, 2000));
        tracker.Add(Enumerable.Range(0, 31).Select(i => new Sample(2 * i, percent, percent * 20, at, 60, at.Length, measured)));
        return tracker.Status(60);
    }

    [Fact]
    public void Measured_values_can_only_shorten_the_range()
    {
        var usual = With(null).Arrival!.Value;
        Measured wind(double speed, double from) => new(Wind.Vector(speed, from), null, 30, 0, "A+B", 20);
        // The drone is in the north, so wind from the south is against it
        Assert.True(With(wind(11, 180)).Arrival < usual - 10);
        Assert.Equal(13, With(wind(11, 180)).Headwind!.Value, 0.1);
        // Only a sector is known: also 45 degrees beside it counts more than exactly there
        Assert.True(With(wind(11, 225)).Headwind > 11 * Math.Cos(Math.PI / 4) + 2);
        Assert.Equal(usual, With(wind(11, 0)).Arrival!.Value, 1e-9);
        Assert.Equal(usual, With(wind(2, 180)).Arrival!.Value, 1e-9);
        // The drone knows a dearer way home than calculated here
        Assert.Equal(usual, With(new(null, 10, 30, 0, null, null)).Arrival!.Value, 1e-9);
        var dear = With(new(null, 50, 30, 0, null, null));
        Assert.InRange(dear.Arrival!.Value, 27, 30);
        Assert.True(dear.TurnIn < With(null).TurnIn);
        Assert.Equal(FlightState.Red, With(new(null, 58, 30, 0, null, null)).State);
        // A cold battery needs more reserve, and a warm one shows that an unknown temperature is no problem
        Assert.Equal(35, With(new(null, null, 8, 0, null, null)).Floor);
        Assert.Equal(30, With(new(null, null, 14, 0, null, null)).Floor);
        Assert.Equal(30, With(null, null, WindOf(4, 90, temperature: null)).Floor);
        Assert.Equal(25, With(new(null, null, 28, 0, null, null), null, WindOf(4, 90, temperature: null)).Floor);
    }

    [Fact]
    public void Above_the_take_off_point_only_the_landing_counts()
    {
        // Landing with 30 %, and the drone still counts 9 % for the way home
        static FlightStatus At(double distance, double height, double? need)
        {
            var tracker = new FlightTracker(Helpers.Known(Aircraft.ByModel("M30T")!, Helpers.WindOf(6, 90))) { Home = Vec.Zero };
            tracker.Add(Enumerable.Range(0, 31).Select(i => new Sample(2 * i, 30, 0, new(distance, 0), height, distance) { Measured = new(Wind.Vector(9, 90), need, 15, null, null, null) }));
            return tracker.Status(60);
        }

        var landing = At(0, 2, 9);
        Assert.InRange(landing.Arrival!.Value, 24, 30);
        Assert.Equal(At(0, 2, null).Arrival!.Value, landing.Arrival.Value, 6);
        // It grows with the distance, and from 50 m on the drone is believed completely
        Assert.InRange(At(25, 50, 15).Arrival!.Value, At(50, 50, 15).Arrival!.Value, At(0, 50, 15).Arrival!.Value);
        foreach (var distance in new[] { 50.0, 300 }) Assert.Equal(At(distance, 50, 15).Arrival!.Value - 3, At(distance, 50, 18).Arrival!.Value, 6);
    }

    [Fact]
    public void Two_batteries_far_apart_are_a_failure()
    {
        Assert.NotEqual(FlightState.Failure, With(new(null, null, 30, 4, null, null)).State);
        var status = With(new(null, null, 30, 14, null, null));
        Assert.Equal(FlightState.Failure, status.State);
        Assert.Equal("Die beiden Akkus liegen 14 Punkte auseinander.", Words.Describe(status).Details[0]);
    }

    [Fact]
    public void A_normal_landing_is_noticed() =>
        Assert.True(FlightOf(Simulation.Fly(new(Aircraft.M30T), Simulation.Route([new(new(300, 0), Hold: 30)])).Samples).Landed);

    [Fact]
    public void Close_to_home_an_empty_battery_and_too_much_wind_are_alarms()
    {
        Assert.Equal(Level.Alarm, LevelOf(Hovering(new(0, 400), 14, Known(Aircraft.M4T, WindOf(4, 180))).Status));
        Assert.Equal(FlightState.NoReturn, Hovering(new(0, 480), 80, Known(Aircraft.M4T, WindOf(14, 180))).Status.State);
        // Directly at home it only has to land
        Assert.Equal(FlightState.Near, Hovering(new(0, 5), 12, Known(Aircraft.M4T, WindOf(4, 180))).Status.State);
    }

    [Fact]
    public void Turning_round_at_red_brings_every_drone_home()
    {
        var dice = new Dice(11);
        for (uint seed = 1; seed <= 120; seed++)
        {
            var type = Aircraft.All[(int)(seed % 3)];
            var (speed, from) = (9 * dice.Next(), 360 * dice.Next());
            var angle = 2 * Math.PI * dice.Next();
            var target = new Vec(Math.Sin(angle), Math.Cos(angle)) * 9000;
            var wind = Wind.Vector(speed, from);
            // The truth is a little worse than the forecast and the battery weaker than usual
            var options = Known(type, new([wind], 2, 12)) with { Payload = 1 };
            FlightTracker? tracker = null;
            var home = false;
            var seen = 0;
            var samples = new List<Sample>();
            var flight = Simulation.Fly(new(type) { Percent = 96, Wind = wind * 1.15, Consumption = 1.08, Seed = seed }, state =>
            {
                tracker ??= new(options) { Home = Vec.Zero };
                samples.Add(new(state.Time, Math.Round(state.Percent), null, state.Position, state.Height, state.Distance));
                tracker.Add(samples.Skip(seen));
                seen = samples.Count;
                home |= tracker.Status(state.Time).State is FlightState.Red or FlightState.NoReturn;
                return !home ? new(target, 14) : state.Distance < 5 ? new(Land: true) : new(Vec.Zero);
            });
            Assert.True(home && flight is { Landed: true, Percent: > 15, Distance: < 20 }, $"seed {seed} {type.Id} {speed:F1} m/s: {flight.Percent:F0} % at {flight.Distance:F0} m");
        }
    }
}
