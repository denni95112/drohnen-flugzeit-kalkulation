namespace FlightTime.Core.Tests;

using static Helpers;

public class EvaluationTests
{
    private static IReadOnlyList<WayHome> WaysHome(Aircraft type, double consumption, Func<SimulationState, Order> plan) => Evaluation.Analyse(
        FlightOf(Simulation.Fly(new(type) { Wind = Wind.Vector(8, 270), Consumption = consumption, Seed = 8 }, plan).Samples), Known(type, WindOf(8, 270))).WaysHome;

    [Fact]
    public void Way_home_is_compared_with_the_calculation()
    {
        FlightSummary Fly(double consumption) => Evaluation.Analyse(
            FlightOf(Simulation.Fly(new(Aircraft.M30T) { Percent = 95, Wind = Wind.Vector(6, 300), Consumption = consumption, Seed = 4 }, Simulation.Route([new(new(2200, -1300), 15, 30)])).Samples),
            Known(Aircraft.M30T, WindOf(6, 300)));
        var usual = Fly(1);
        var way = Assert.Single(usual.WaysHome);
        Assert.Equal(6, way.Headwind!.Value, 0.3);
        Assert.Equal(way.Expected!.Value, way.Used!.Value, 2.5);
        Assert.True(way.Excess < 0 && way.Cautious > way.Expected);
        Assert.Equal(1, usual.Factor!.Value, 0.08);
        var much = Fly(1.9);
        Assert.True(much.WaysHome[0].Excess > 5);
        Assert.Equal(1.9, much.Factor!.Value, 0.2);
    }

    [Fact]
    public void A_search_near_home_is_no_way_home() =>
        Assert.Empty(WaysHome(Aircraft.M4T, 1, Simulation.Route([new(new(300, 0), Hold: 200)])));

    [Fact]
    public void A_slow_search_towards_home_is_no_way_home_but_a_drone_held_up_by_the_wind_is()
    {
        Func<SimulationState, Order> Plan(double speed) => state => state.Time < 120 ? new(new(900, 0)) : state.Distance < 5 ? new(Land: true) : new(Vec.Zero, speed);
        IReadOnlyList<WayHome> Fly(double wind, double speed) => Evaluation.Analyse(
            FlightOf(Simulation.Fly(new(Aircraft.M30T) { Wind = Wind.Vector(wind, 270), Seed = 8 }, Plan(speed)).Samples), Known(Aircraft.M30T, WindOf(wind, 270))).WaysHome;
        Assert.Empty(Fly(3, 3));
        Assert.Single(Fly(12, 3.5));
    }

    [Fact]
    public void Ways_home_that_did_not_arrive_are_judged()
    {
        // Turned round much too far out with a battery that is much too weak
        var lost = Assert.Single(WaysHome(Aircraft.M30T, 1.7, state => state.Time < 330 ? new(new(6000, 0), 16) : new(Vec.Zero)));
        Assert.False(lost.Arrived);
        Assert.True(lost.Excess > 5);
        var elsewhere = Assert.Single(WaysHome(Aircraft.M30T, 1, state => state.Distance < 1500 ? new(new(1600, 0)) : new(Land: true)));
        Assert.True(elsewhere is { Unjudged: true, Excess: null });
    }

    [Fact]
    public void Hovering_on_the_way_is_no_mistake_of_the_calculation()
    {
        WayHome Fly(double consumption)
        {
            var waited = 0;
            return WaysHome(Aircraft.M30T, consumption, state =>
            {
                if (state.Time < 150) return new(new(2000, 0));
                if (state.Distance < 1100 && waited < 240)
                {
                    waited += 2;
                    return new();
                }
                return state.Distance < 5 ? new(Land: true) : new(Vec.Zero);
            })[0];
        }
        Assert.True(Fly(1) is { Excess: < 0, Pause: > 200 });
        Assert.True(Fly(1.9).Excess > 5);
    }

    [Fact]
    public void Wind_from_the_controller_counts_after_the_landing_too()
    {
        // The forecast said 3 m/s, in truth it blew with 11
        var flight = FlightOf(Simulation.Fly(new(Aircraft.M30T) { Wind = Wind.Vector(11, 270), Seed = 8 }, Simulation.Route([new(new(3200, 0), 15, 20)])).Samples);
        var options = Known(Aircraft.M30T, WindOf(3, 270));
        Assert.True(Evaluation.Analyse(flight, options).WaysHome[0].Excess > 5);
        Assert.True(Evaluation.Analyse(flight, options with { TypedWind = _ => 11 }).WaysHome[0].Excess < 0);
    }

    [Fact]
    public void Settings_in_force_on_the_way_home_count()
    {
        var flight = FlightOf(Simulation.Fly(new(Aircraft.M30T) { Wind = Wind.Vector(11, 270), Seed = 8 }, Simulation.Route([new(new(3200, 0), 15, 20)])).Samples);
        var first = flight.Samples[0].Time;
        // Strict at the take-off, loosened two minutes later: the display was too calm on the way home
        var options = Known(Aircraft.M30T, WindOf(3, 270)) with { Settings = new() { MinHeadwind = 13 } };
        Assert.True(Evaluation.Analyse(flight, options).WaysHome[0].Excess < 0);
        var loosened = options with { InForce = time => new(new() { MinHeadwind = time < first + 120 ? 13 : 7 }, null, 1) };
        Assert.True(Evaluation.Analyse(flight, loosened).WaysHome[0].Excess > 5);
        Assert.Equal(7, Replay.Follow(flight, loosened).Results.Last(result => result.Headwind is not null && result.Time < first + 200).Headwind);
    }

    [Fact]
    public void A_weak_battery_is_found_and_usual_ones_are_left_alone()
    {
        static Dictionary<long, BatteryComparison> Series(double weak, int count, uint seed)
        {
            var dice = new Dice(seed);
            var spread = Enumerable.Range(0, 4).Select(_ => 0.03 * dice.Normal()).ToArray();
            if (weak > 0) spread[0] = Math.Log(1 + weak);
            return Batteries.Compare(Enumerable.Range(0, 4 * count).Select(i =>
            {
                var season = 0.08 * Math.Sin(i * 2 / 365.0 * 2 * Math.PI);
                var odd = dice.Next() < 0.03 ? 0.35 : 0;
                return new BatteryFlight { Time = i * 2 * 86400, Minutes = 0, From = 0, To = 0, Battery = i % 4 + 1, Factor = Math.Exp(spread[i % 4] + season + 0.08 * dice.Normal() + odd) };
            }));
        }
        var found = Enumerable.Range(1, 300).Count(seed => Series(0.15, 20, (uint)seed)[1].Weak);
        var wrong = Enumerable.Range(5001, 300).Sum(seed => Series(0, 30, (uint)seed).Values.Count(battery => battery.Weak));
        Assert.True(found >= 240, $"found {found} of 300");
        Assert.True(wrong <= 24, $"wrong {wrong} of 1200");
    }

    [Fact]
    public void Only_a_higher_consumption_with_enough_flights_counts_live()
    {
        Assert.Null(Batteries.LiveFactor(null));
        Assert.Null(Batteries.LiveFactor(new(9, 20, 3, true)));
        Assert.Null(Batteries.LiveFactor(new(20, -5, 3, false)));
        Assert.Equal(1.12, Batteries.LiveFactor(new(20, 12, 3, true))!.Value, 1e-9);
        Assert.Equal(1.3, Batteries.LiveFactor(new(20, 60, 3, true)));
    }

    [Fact]
    public void Choice_of_the_battery_belongs_to_the_flight_during_which_it_was_made()
    {
        static BatteryFlight Flight(double time, double from, double to, long? battery = null) =>
            new() { Time = time, Minutes = 10, From = from, To = to, Fixed = battery is not null, Battery = battery };
        static long?[] Assign(BatteryFlight[] flights, params BatteryUse[] uses)
        {
            Batteries.Assign(flights, uses);
            return flights.Select(flight => flight.Battery).ToArray();
        }
        Assert.Equal([null, 2, null], Assign([Flight(0, 98, 40), Flight(900, 97, 50), Flight(1800, 96, 60)], new BatteryUse(960, 2)));
        Assert.Equal([2, 2], Assign([Flight(0, 98, 70), Flight(900, 70, 40)], new BatteryUse(100, 2))); // landing without a change
        Assert.Equal([null, 3], Assign([Flight(0, 98, 40), Flight(900, 97, 50)], new BatteryUse(840, 3))); // entered a minute before the take-off
        Assert.Equal([3, null], Assign([Flight(0, 98, 40), Flight(900, 97, 50)], new BatteryUse(620, 3))); // still at the landing
        Assert.Equal([1, 5], Assign([Flight(0, 98, 40), Flight(900, 97, 50, 5)], new BatteryUse(100, 1), new BatteryUse(960, 2))); // by hand counts more
    }
}
