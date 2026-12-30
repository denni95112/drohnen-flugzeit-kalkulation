namespace FlightTime.Core.Tests;

using static Helpers;

public class FormulaTests
{
    private static readonly Vec North = new(0, 1);
    private static WayConditions Conditions(double hover, Vec wind, double extra = 3.3, double least = 7) => new(hover, [wind], extra, least, Air.Standard, 15);

    [Theory]
    [InlineData(0, 0, -5)]
    [InlineData(90, -5, 0)]
    [InlineData(180, 0, 5)]
    [InlineData(270, 5, 0)]
    public void Wind_direction_says_where_it_comes_from(double from, double x, double y)
    {
        Assert.True(Wind.Vector(5, from).DistanceTo(new(x, y)) < 1e-9);
        Assert.Equal(from, Wind.DirectionFrom(Wind.Vector(5, from)), 6);
    }

    [Fact]
    public void Headwind_on_the_way_home_costs_more_in_every_direction()
    {
        for (var direction = 0; direction < 360; direction += 45)
        {
            var wind = Wind.Vector(9, direction);
            var away = wind.Unit() * 2500; // carried away by the wind, so the way home is against it
            var options = Known(Aircraft.M30T, WindOf(9, direction));
            Assert.True(Arrival(away, 80, options) < Arrival(away * -1, 80, options) - 10);
        }
    }

    [Fact]
    public void Power_fits_to_the_values_of_DJI_and_rises_at_high_speed()
    {
        Assert.Equal(0.857, Aircraft.M4T.Power(9), 0.02);
        Assert.Equal(1.008, Aircraft.M4T.Power(14), 0.01);
        Assert.Equal(2.36, Aircraft.M30T.Power(21.5), 0.05); // measured on a long way home: about 2.4 times hovering
        Assert.Equal(Aircraft.M30T.Power(20), Aircraft.M30T.Power(20, 1.1)); // warm air is no advantage
        Assert.True(Aircraft.M30T.Power(20, 1.34) > 1.05 * Aircraft.M30T.Power(20)); // cold air costs more
    }

    [Fact]
    public void Percent_per_kilometre_against_the_wind()
    {
        Assert.Equal(12.6, 1000 * Way.CostPerMetre(Aircraft.M30T, North, Conditions(2.95 * 1.1, new(0, -7.6))), 0.1);
        Assert.Equal(12.7, 1000 * Way.CostPerMetre(Aircraft.M4T, North, Conditions(3.05 * 1.1, new(0, -7.6))), 0.6);
    }

    [Fact]
    public void Cost_never_falls_when_the_wind_gets_stronger_until_there_is_no_way_back()
    {
        foreach (var type in Aircraft.All)
        {
            foreach (var across in new[] { 0, 3, 8 })
            {
                double last = 0;
                for (var i = 0; i <= 200; i++)
                {
                    var cost = Way.CostPerMetre(type, North, Conditions(3, new(across, -0.1 * i)));
                    Assert.True(cost >= last - 1e-12);
                    last = cost;
                }
                Assert.Equal(double.PositiveInfinity, last);
            }
        }
        // 10.7 m/s and the margin are the limit in normal mode
        Assert.True(double.IsFinite(Way.CostPerMetre(Aircraft.M30T, North, Conditions(3, new(0, -10.6)))));
        Assert.True(double.IsInfinity(Way.CostPerMetre(Aircraft.M30T, North, Conditions(3, new(0, -10.8)))));
    }

    [Fact]
    public void Tailwind_on_the_way_home_is_never_counted()
    {
        double Cost(double tailwind) => Way.CostPerMetre(Aircraft.M30T, North, Conditions(3, new(0, tailwind)));
        Assert.Equal(Cost(10), Cost(3));
        Assert.Equal(Cost(10), Cost(0));
    }

    [Fact]
    public void Percent_to_points_and_back()
    {
        foreach (var type in Aircraft.All)
        {
            for (var percent = -5.0; percent <= 100; percent += 2.5) Assert.Equal(percent, type.ToPercent(type.ToPoints(percent)), 1e-9);
            Assert.True(type.ToPoints(100) > type.ToPoints(99));
        }
    }

    [Theory]
    [InlineData("M30T", 15, 25)]
    [InlineData("M30T", 4, 28)]
    [InlineData("M30T", -1, 30)]
    [InlineData("M4T", 9, 30)]
    [InlineData("M4T", -1, 35)]
    public void Landing_reserve_is_higher_when_it_is_cold(string type, double temperature, double expected) =>
        Assert.Equal(expected, HomeConditions.For(Aircraft.ById(type)!, new(), WindOf(0, 0, temperature: temperature), null).Floor);

    [Fact]
    public void Landing_reserve_is_never_below_20_percent()
    {
        double Floor(FlightSettings settings, double temperature) => HomeConditions.For(Aircraft.M4T, settings, WindOf(0, 0, temperature: temperature), null).Floor;
        Assert.Equal(20, Floor(new() { Floor = 5 }, 15));
        Assert.Equal(25, Floor(new() { ColdFloor = false }, -1));
    }

    [Fact]
    public void Printed_card_agrees_with_the_calculation()
    {
        foreach (var (wind, perKilometre) in TurnCard.Winds)
        {
            for (var km = 1; km <= 5; km++)
            {
                if (TurnCard.Percent(km, perKilometre) is not { } percent) continue;
                // The reaction time costs about one point more than the card says
                var status = Hovering(new(0, km * 1000), Math.Min(100, percent + 4), Known(Aircraft.M30T, new([new(0, wind)], 1, 15))).Status;
                Assert.True(status.Arrival >= status.Floor - 0.5, $"{wind} m/s, {km} km: {percent} % leaves {status.Arrival}");
            }
        }
        Assert.Equal(75, TurnCard.Percent(3, 15));
        Assert.Null(TurnCard.Percent(5, 20));
    }

    [Theory]
    [InlineData("Matrice 30T", "M30T")]
    [InlineData("M30T", "M30T")]
    [InlineData("DJI Matrice 30", "M30T")]
    [InlineData("Matrice 4T", "M4T")]
    [InlineData("M4E", "M4T")]
    [InlineData("Matrice 300 RTK", "M300")]
    [InlineData("Mavic 3T", null)]
    [InlineData("Matrice 350 RTK", null)]
    [InlineData(null, null)]
    public void Only_known_models_get_values(string? model, string? type) => Assert.Equal(type, Aircraft.ByModel(model)?.Id);

    [Fact]
    public void Forecast_age_next_hour_and_missing_values()
    {
        double?[] zero = [0, 0, 0];
        var point = new ForecastPoint([0, 3600, 7200], [10, 11, 12], [1000, 1001, 1002], [5, 6, 7], zero, [8, null, 9], [90, 90, 90], [20, 20, 20], zero);
        var wind = new Forecast(-7200, [point]).At(1800)!;
        Assert.Equal(3, wind.Vectors.Count); // without the missing value
        Assert.Equal((2.5, 10), (wind.AgeHours, wind.Temperature));
        Assert.Equal(5, new Forecast(0, [point]).At(0, 150)!.Vectors.Count); // higher return height
        Assert.True(new Forecast(-7200, [point]).At(200000)!.AgeHours > 24); // after the end
        Assert.Null(new Forecast(0, []).At(0));

        double?[] first = [9, null, null], none = [null, null, null];
        var gap = new Forecast(0, [new([0, 3600, 7200], first, first, first, first, none, none, none, none)]).At(7300)!;
        Assert.True(gap.Vectors.Count > 0 && gap.AgeHours >= 2); // an hour without values takes the last one
    }

    [Fact]
    public void Coordinates_there_and_back()
    {
        var start = new GeoPoint(54, 9);
        var metres = start.Move(new(1200, -800)).From(start);
        Assert.True(metres.DistanceTo(new(1200, -800)) < 1e-6);
    }
}
