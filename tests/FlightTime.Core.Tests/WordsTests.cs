namespace FlightTime.Core.Tests;

public class WordsTests
{
    private static readonly FlightStatus Usual = new()
    {
        Time = 0, Age = 2, Percent = 63, Distance = 3240, Floor = 25, WindKnown = true, TemperatureKnown = true, Headwind = 10.9, Arrival = 38.7, TurnIn = 250, TurnDistance = 4000, State = FlightState.Ok
    };

    private static (string, string) Say(FlightStatus status)
    {
        var words = Words.Describe(status);
        return (words.Title, words.Value);
    }

    [Fact]
    public void Every_state_is_told_in_words()
    {
        Assert.Equal(("Umkehren in etwa 4 min", "Zuhause noch 38 %"), Say(Usual));
        Assert.Equal("Umkehren in weniger als 1 min", Say(Usual with { TurnIn = 45 }).Item1);
        Assert.Equal("Umkehren in über 30 min", Say(Usual with { TurnIn = null, TurnDistance = null }).Item1);
        Assert.Equal("Landen in etwa 4 min", Say(Usual with { TurnDistance = 80 }).Item1);
        Assert.Equal("Bald umkehren, in etwa 1 min", Say(Usual with { State = FlightState.Yellow, TurnIn = 100 }).Item1);
        Assert.Equal(("Jetzt umkehren", "Zuhause noch 22 %"), Say(Usual with { State = FlightState.Red, Arrival = 22.9 }));
        Assert.Equal("Zuhause noch unter 0 %", Say(Usual with { State = FlightState.Red, Arrival = -3 }).Item2);
        Assert.Equal(("Jetzt umkehren", "Kein sicherer Rückweg"), Say(Usual with { State = FlightState.NoReturn, Arrival = double.NegativeInfinity }));
        Assert.Equal(("Keine Daten seit 47 s", "Im Zweifel umkehren"), Say(Usual with { State = FlightState.NoData, Age = 47.2, TurnBack = true }));
        Assert.Equal(("Akku-Ausfall möglich", "Sofort landen"), Say(Usual with { State = FlightState.Failure, Drop = 48 }));
        Assert.Equal(("Heimflug", "Verbrauch wird gemessen"), Say(Usual with { State = FlightState.Home, Arrival = null }));
        Assert.Equal("Heimflug: knapp", Say(Usual with { State = FlightState.Home, Arrival = 12.4 }).Item1);
        Assert.Equal("Landereserve erreicht", Say(Usual with { State = FlightState.Near, Arrival = 21 }).Item1);
        Assert.Equal(["Noch keine Messwerte."], Words.Describe(null).Details);
        Assert.Equal(["Der Startpunkt ist nicht bekannt."], Words.Describe(Usual with { State = FlightState.Unknown }).Details);
    }

    [Theory]
    [InlineData(FlightState.Red, true, Level.Alarm)]
    [InlineData(FlightState.NoReturn, true, Level.Alarm)]
    [InlineData(FlightState.Failure, true, Level.Alarm)]
    [InlineData(FlightState.NoData, true, Level.Alarm)]
    [InlineData(FlightState.NoData, false, Level.Grey)]
    [InlineData(FlightState.Yellow, false, Level.Warning)]
    [InlineData(FlightState.Ok, false, Level.Normal)]
    [InlineData(FlightState.Near, false, Level.Normal)]
    [InlineData(FlightState.Unknown, false, Level.Grey)]
    public void Only_real_alarms_are_alarms(FlightState state, bool turnBack, Level level)
    {
        Assert.Equal(level, Words.Describe(Usual with { State = state, TurnBack = turnBack }).Level);
        // A locked type shows alarms, but nothing that calms
        Assert.Equal(level == Level.Alarm ? Level.Alarm : Level.Grey, Words.Describe(Usual with { State = state, TurnBack = turnBack }, true).Level);
    }

    [Fact]
    public void Locked_type_shows_only_measured_numbers()
    {
        var red = Words.Describe(Usual with { State = FlightState.Red, Arrival = 22 }, true);
        Assert.Equal(("Jetzt umkehren", ""), (red.Title, red.Value));
        Assert.Contains("Dieser Typ ist gesperrt. Kein Alarm heißt nicht, dass der Heimweg reicht.", red.Details);
        var calm = Words.Describe(Usual, true);
        Assert.Equal(("Für diesen Typ gesperrt", "Es gilt die Umkehrkarte"), (calm.Title, calm.Value));
        Assert.Equal("Akku 63 %, 3,2 km vom Startpunkt", calm.Details[0]);
    }

    [Fact]
    public void Details_name_wind_reserve_and_consumption()
    {
        Assert.Equal(["Akku 63 %, 3,2 km vom Startpunkt", "Heimweg mit 11 m/s Gegenwind gerechnet", "Mindestakku 25 %"], Words.Describe(Usual).Details);
        Assert.Contains("Wind unbekannt, mit 10 m/s Gegenwind gerechnet", Words.Describe(Usual with { WindKnown = false, Headwind = 10 }).Details);
        Assert.Contains("Mindestakku 30 % (davon 5 wegen Kälte)", Words.Describe(Usual with { Floor = 30, ColdPoints = 5 }).Details);
        Assert.Contains("Mindestakku 30 % (davon 5 weil die Temperatur unbekannt ist)", Words.Describe(Usual with { Floor = 30, ColdPoints = 5, TemperatureKnown = false }).Details);
        Assert.Contains("Verbrauch 40 % höher als üblich", Words.Describe(Usual with { Consumption = 1.4 }).Details);
        Assert.Contains("Daten 14 s alt", Words.Describe(Usual with { Age = 14 }).Details);
    }

    [Fact]
    public void Nothing_promises_that_a_way_is_safe() =>
        Assert.DoesNotContain("sicher", string.Join(' ', Words.Describe(Usual).Details.Append(Words.Describe(Usual).Title)), StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Wind_before_the_take_off()
    {
        Assert.Equal(["Wind in Flughöhe: 8 m/s aus Nordwest.", "Hinflug nach Südost = Rückenwind. Der Heimweg kostet dann etwa 3,1-mal so viel Akku wie der Hinweg."],
            Words.DescribeWind(Helpers.WindOf(8, 310), Aircraft.M30T));
        Assert.Contains("Das liegt über der Windgrenze von DJI (12 m/s).", Words.DescribeWind(Helpers.WindOf(13, 310), Aircraft.M30T));
        Assert.Single(Words.DescribeWind(null, Aircraft.M30T));
    }
}
