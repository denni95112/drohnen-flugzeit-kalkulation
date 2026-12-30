using System.Net;
using System.Net.Http.Json;
using FlightTime.Core;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace FlightTime.Server.Tests;

using static ClientExtensions;

public class LiveTests
{
    [Fact]
    public async Task Before_the_take_off_the_wind_is_shown()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 10));
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.Shows(message => message.Idle.Details.Any(line => line.Contains("Hinflug")));
        Assert.Empty(message.Drones);
        Assert.Equal("Keine Drohne in der Luft", message.Idle.Title);
        Assert.Equal("Wind in Flughöhe: 8 m/s aus Nordwest.", message.Idle.Details[0]);
    }

    [Theory]
    [InlineData(100, 0)]
    [InlineData(160, 0)]
    [InlineData(250, 0)]
    [InlineData(560, 0)]
    // Seconds without data, then the drone goes on flying
    [InlineData(150, 45)]
    [InlineData(250, 60)]
    public async Task Display_is_the_same_as_the_calculation(double flown, double silent)
    {
        var world = new World();
        var drone = Station.Drone(world, "tailwind", flown + silent);
        world.Drones.Add(drone);
        if (silent > 0) world.DataEnd = drone.Samples[0].Time + flown;
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.ShowsDrone(view => view.ForecastRun is not null);
        var view = Assert.Single(message.Drones);

        var known = drone.Samples.Where(sample => sample.Time <= Math.Min(message.Time - view.Age + 0.6, world.DataEnd ?? double.MaxValue)).ToList();
        var flight = Telemetry.SplitFlights(Telemetry.Clean(known))[^1];
        var expected = Replay.Follow(flight, new(Aircraft.M30T) { Wind = _ => new([Wind.Vector(8, 300)], 2, 12, 1013) }).Tracker.Status(message.Time);
        Assert.Equal(expected.State, view.State);
        Assert.Equal(Words.Describe(expected).Title, view.Title);
        Assert.Equal(expected.Distance!.Value, view.Distance!.Value, 35.0);
        var map = Assert.Single(station.Live.Snapshot().Maps);
        // No line without data or a safe way home, and the way home only as an alarm
        Assert.Equal(expected.State is FlightState.Ok or FlightState.Yellow or FlightState.Home && expected.Arrival >= 25, map.Line.Count == 72);
        Assert.Equal(expected.State is FlightState.Red or FlightState.NoReturn, map.Alarm);
    }

    [Fact]
    public async Task Pages_get_everything_at_once_and_every_second()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 120));
        await using var station = new Station(world);
        var client = await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        var cookie = station.Services.GetRequiredService<Login>();
        Assert.True(cookie.IsSetUp);
        using var login = await client.PostAsJsonAsync("/api/login", new { password = Station.Password });
        var connection = new HubConnectionBuilder().WithUrl("http://localhost/live-daten", options =>
        {
            options.HttpMessageHandlerFactory = _ => station.Server.CreateHandler();
            options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            options.Headers["Cookie"] = login.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        }).AddJsonProtocol(options => Json.Set(options.PayloadSerializerOptions)).Build();
        var messages = new List<LiveMessage>();
        var maps = new List<MapMessage>();
        connection.On<LiveMessage>("live", message => { lock (messages) messages.Add(message); });
        connection.On<MapMessage>("map", map => { lock (maps) maps.Add(map); });
        await connection.StartAsync();
        await Until(() => maps.Count >= 1 && messages.Count >= 4, "messages");
        Assert.Equal("Florian 1", messages[0].Drones[0].Name);
        Assert.InRange(messages[3].Time - messages[1].Time, 1.5, 3);
        Assert.True(maps[0].Line.Count == 72 && maps[0].Trail.Count > 20);
        await connection.DisposeAsync();
    }

    [Fact]
    public async Task Red_stays_red_when_uav_bos_fails_and_the_age_is_shown()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 270));
        await using var station = new Station(world);
        await station.Ready();
        await station.ShowsDrone(view => view.State == FlightState.Red);
        world.UavBosDown = HttpStatusCode.BadGateway;
        var message = await station.Shows(message => message.Problem is not null);
        Assert.Contains("antwortet nicht für Florian 1", message.Problem);
        message = await station.ShowsDrone(view => view.Age >= 12, 20);
        Assert.Equal(FlightState.Red, message.Drones[0].State);
        Assert.Contains(message.Drones[0].Details, line => line.StartsWith("Daten ") && line.EndsWith(" s alt"));
        world.UavBosDown = null;
        await station.Shows(message => message.Problem is null && message.Drones[0].Age < 8, 20);
    }

    [Fact]
    public async Task Without_uav_bos_nobody_believes_that_no_drone_is_flying()
    {
        var world = new World { UavBosDown = HttpStatusCode.ServiceUnavailable };
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.Shows(message => message.Problem is not null && message.Unseen);
        Assert.Equal("Keine Aussage möglich", message.Idle.Title);
        Assert.Contains("wäre hier nicht zu sehen", message.Idle.Details[0]);
        world.UavBosDown = HttpStatusCode.Unauthorized;
        world.Offset += 60;
    }

    [Fact]
    public async Task Few_requests_for_the_telemetry()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "search", 100));
        await using var station = new Station(world);
        await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        var (before, wind) = (world.Count("/telemetry/history"), world.Count("open-meteo"));
        await Task.Delay(11000);
        Assert.InRange(world.Count("/telemetry/history") - before, 1, 3);
        Assert.Equal(wind, world.Count("open-meteo"));
        // Only the rounded place leaves the server
        Assert.All(world.Requests.Where(request => request.Contains("latitude=")), request => Assert.Contains("latitude=54.1,54.2,54.0,54.1,54.1&longitude=8.9,8.9,8.9,9.0,8.8&", request));
    }

    [Fact]
    public async Task What_the_crew_enters_counts_at_once()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "search", 200));
        world.Wind = (3, 90);
        await using var station = new Station(world);
        var client = await station.Ready();
        bool Headwind(DroneView view, int speed) => view.Details.Contains($"Heimweg mit {speed} m/s Gegenwind gerechnet");
        await station.ShowsDrone(view => Headwind(view, 7));
        await client.Post("/api/drones/drone-1/wind", new { speed = 2 });
        await Task.Delay(1500);
        await station.ShowsDrone(view => Headwind(view, 7), 2);
        await client.Post("/api/drones/drone-1/wind", new { speed = 11 });
        await station.ShowsDrone(view => Headwind(view, 12), 4);
        await client.Put("/api/flight", new { floor = 35 });
        await station.ShowsDrone(view => view.Details.Contains("Mindestakku 35 %"), 4);
        Assert.Contains("zwischen 20 und 60", await client.PutAsJsonAsync("/api/flight", new { floor = 5 }).Refused());
        Assert.Contains("zwischen 0 und 40", await client.PostAsJsonAsync("/api/drones/drone-1/wind", new { speed = 400 }).Refused());
        Assert.Contains("Diese Drohne gibt es nicht", await client.PostAsJsonAsync("/api/drones/other/wind", new { speed = 4 }).Refused());

        await client.Post("/api/batteries", new { type = "M4T", label = "7" });
        await client.Post("/api/batteries", new { type = "M30T", label = "8" });
        var batteries = (await client.Get("/api/entries")).GetProperty("batteries").EnumerateArray().ToDictionary(item => item.GetProperty("label").GetString()!, item => item.GetProperty("id").GetInt64());
        await client.Post("/api/drones/drone-1/battery", new { battery = batteries["7"] });
        await station.ShowsDrone(view => view.Battery == "7", 4);
        Assert.Contains("Diesen Akku gibt es nicht", await client.PostAsJsonAsync("/api/drones/drone-1/battery", new { battery = batteries["8"] }).Refused());
    }

    [Fact]
    public async Task Without_a_forecast_more_headwind_is_assumed()
    {
        var world = new World { WindDown = true };
        world.Drones.Add(Station.Drone(world, "upwind", 100));
        await using var station = new Station(world);
        await station.Ready();
        await station.ShowsDrone(view => view.Details.Contains("Wind unbekannt, mit 10 m/s Gegenwind gerechnet") && view.Details.Any(line => line.Contains("weil die Temperatur unbekannt ist")));
    }

    [Fact]
    public async Task A_restart_gives_the_same_also_without_the_weather_service()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 170));
        string folder;
        await using (var station = new Station(world))
        {
            folder = station.Folder;
            await station.Ready();
            await station.ShowsDrone(view => view.ForecastRun is not null);
        }
        world.WindDown = true;
        await using var again = new Station(world, folder);
        await again.Ready();
        await again.ShowsDrone(view => view.Details.Contains("Heimweg mit 11 m/s Gegenwind gerechnet"));
    }

    [Fact]
    public async Task A_model_without_values_is_shown_but_not_calculated()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "search", 150) with { Model = "Mavic 3T" });
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.ShowsDrone(view => view.Position is not null);
        Assert.Equal((Level.Grey, "Keine Aussage möglich"), (message.Drones[0].Level, message.Drones[0].Title));
        Assert.Empty(station.Live.Snapshot().Maps[0].Line);
    }

    [Fact]
    public async Task Two_drones_have_their_own_forecast()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 120));
        world.Drones.Add(Station.Drone(world, "search", 120, "drone-2", "Florian 2", 55.2));
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.Shows(message => message.Drones.Count == 2 && message.Drones.All(view => view.ForecastRun is not null));
        Assert.Equal(["Florian 1", "Florian 2"], message.Drones.Select(view => view.Name));
        Assert.Contains(world.Requests, request => request.Contains("latitude=55.2"));
    }

    [Fact]
    public async Task A_flying_drone_stays_when_the_list_forgets_it()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 270));
        world.Drones.Add(Station.Drone(world, "search", -5000, "drone-2", "Florian 2"));
        await using var station = new Station(world);
        await station.Ready();
        await station.ShowsDrone(view => view.State == FlightState.Red);
        world.Hidden = "drone-1";
        station.Live.ReadList();
        var message = await station.Shows(message => message.Problem is not null);
        Assert.Equal("UAV-BOS nennt Florian 1 nicht mehr in der Geräteliste. Die Anzeige läuft weiter.", message.Problem);
        Assert.Equal(FlightState.Red, message.Drones[0].State);
        world.Hidden = "drone-2";
        station.Live.ReadList();
        message = await station.Shows(message => message.Problem is null && message.Looked.Count == 1);
        Assert.Equal("Florian 1", message.Drones[0].Name);
    }

    [Fact]
    public async Task Without_gps_the_distance_0_is_not_believed()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 270));
        await using var station = new Station(world);
        await station.Ready();
        await station.ShowsDrone(view => view.State == FlightState.Red);
        var lost = world.Now;
        world.Distort = sample => sample.Time > lost ? sample with { Position = null, HomeDistance = 0 } : sample;
        var message = await station.ShowsDrone(view => view.Age >= 12, 25);
        Assert.Equal(FlightState.Red, message.Drones[0].State);
        Assert.True(message.Drones[0].Distance > 3000);
    }

    [Fact]
    public async Task Without_a_battery_value_the_drone_is_shown_without_a_statement()
    {
        var world = new World { Distort = sample => sample with { Percent = null } };
        world.Drones.Add(Station.Drone(world, "tailwind", 200));
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.ShowsDrone(view => view.Position is not null);
        Assert.Equal((Level.Grey, "Keine Aussage möglich"), (message.Drones[0].Level, message.Drones[0].Title));
        Assert.Contains("keinen Akkustand", message.Drones[0].Details[0]);
    }

    [Fact]
    public async Task Landed_somewhere_else_is_no_alarm()
    {
        var world = new World();
        var flight = Simulation.Fly(new(Aircraft.M30T) { Seed = 3, Start = Math.Floor(world.Now) - 400 }, state => state.Distance < 895 ? new(new(900, 0)) : new(Land: true));
        world.Drones.Add(new("drone-1", "Florian 1", "Matrice 30T", new(54.13, 8.86), flight.Samples));
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.Shows(message => message.Idle.Details.Any(line => line.Contains("gelandet")));
        Assert.Equal("Florian 1 ist gelandet, 900 m vom Startpunkt.", message.Idle.Details[0]);
        Assert.Empty(message.Drones);
    }

    [Fact]
    public async Task Values_measured_by_the_drone_are_used()
    {
        var world = new World { MeasuredWind = (12, 315), HomeNeed = 30 };
        world.Drones.Add(Station.Drone(world, "tailwind", 120));
        world.Batteries["drone-1"] = (["1581F000000A1B2", "1581F000000C3D4"], 58);
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.ShowsDrone(view => view.ForecastRun is not null);
        Assert.Contains("Wind laut Drohne 12 m/s aus Nordwest", message.Drones[0].Details);
        Assert.Contains("Rückflug laut Drohne 30 % Akku", message.Drones[0].Details);
        Assert.Contains("Heimweg mit 14 m/s Gegenwind gerechnet", message.Drones[0].Details);
    }

    [Fact]
    public async Task A_battery_is_found_by_its_serial_number_and_gets_its_number_once()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "search", 150));
        world.Drones.Add(Station.Drone(world, "gap", 100, "drone-2", "Florian 2"));
        world.Batteries["drone-1"] = (["6QCDK7A00A1B2"], 58);
        world.Batteries["drone-2"] = (["6QCDK7A00C3D4"], 7);
        await using var station = new Station(world);
        var client = await station.Ready();
        var message = await station.Shows(message => message.Drones.Count == 2 && message.Drones.All(view => view.IsFound));
        Assert.Equal(["…A1B2", "…C3D4"], message.Drones.Select(view => view.Battery));
        await client.Put($"/api/batteries/{message.Drones[0].NewBattery}", new { label = "5" });
        Assert.Equal("Diese Nummer hat schon ein anderer Akku.", await client.PutAsJsonAsync($"/api/batteries/{message.Drones[1].NewBattery}", new { label = "5" }).Refused());
        // One that was entered by hand before keeps its flights and gets the serial number
        await client.Post("/api/batteries", new { type = "M4T", label = "6" });
        var six = station.Services.GetRequiredService<BatteryBook>().All().Single(battery => battery.Label == "6").Id;
        await client.Put($"/api/batteries/{message.Drones[1].NewBattery}", new { label = "6" });
        message = await station.Shows(message => message.Drones.Select(view => view.Battery).SequenceEqual(["5", "6"]));
        Assert.All(message.Drones, view => Assert.Null(view.NewBattery));
        var batteries = station.Services.GetRequiredService<BatteryBook>().All();
        Assert.Equal([("5", 58), ("6", 7)], batteries.Select(battery => (battery.Label, battery.Cycles!.Value)));
        Assert.Equal(six, batteries[1].Id);
    }

    [Fact]
    public async Task After_a_battery_change_no_battery_is_named_but_a_weak_one_still_counts()
    {
        var world = new World();
        // Landed with about 60 %, started again with 97 %
        var one = Simulation.Fly(new(Aircraft.M30T) { Percent = 85, Start = Math.Floor(world.Now) - 700 }, Simulation.Route([new(new(400, 0), Hold: 200)])).Samples;
        var two = Simulation.Fly(new(Aircraft.M30T) { Percent = 97, Seed = 2, Start = one[^1].Time + 40 }, Simulation.Route([new(new(900, 0), Hold: 900)])).Samples;
        world.Drones.Add(new("drone-1", "Florian 1", "Matrice 30T", new(54.13, 8.86), [.. one, .. two]));
        await using var station = new Station(world);
        var client = await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        var database = station.Services.GetRequiredService<Database>();
        await client.Post("/api/batteries", new { type = "M30T", label = "5" });
        database.Execute("UPDATE battery SET factor = 1.3");
        database.Execute("INSERT INTO battery_use (device, t, battery) SELECT 'drone-1', @0, id FROM battery", one[0].Time + 60);
        var before = station.Live.Flying()[0].Status!.Arrival;
        station.Live.Recalculate();
        await Until(() => station.Live.Flying()[0].Status!.Arrival < before - 1.5, "the weak battery counts");
        Assert.Null(station.Live.Snapshot().Message!.Drones[0].Battery);
        // Chosen for this flight it is named
        await client.Post("/api/drones/drone-1/battery", new { battery = 1 });
        await station.ShowsDrone(view => view.Battery == "5");
    }

    [Fact]
    public async Task Slow_answers_and_a_history_that_is_behind_are_no_failure()
    {
        var world = new World { Delay = TimeSpan.FromSeconds(4.5), HistoryLag = 40 };
        world.Drones.Add(Station.Drone(world, "upwind", 140));
        await using var station = new Station(world);
        await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null && view.Age < 15, 40);
        for (var i = 0; i < 24; i++)
        {
            await Task.Delay(500);
            var message = station.Live.Snapshot().Message!;
            Assert.Null(message.Problem);
            Assert.NotEqual(FlightState.NoData, message.Drones[0].State);
        }
    }

    [Fact]
    public async Task Nobody_is_sent_to_a_place_where_the_drone_did_not_land()
    {
        var world = new World();
        // It comes home while no data arrive
        var flight = Simulation.Fly(new(Aircraft.M30T) { Seed = 3, Start = Math.Floor(world.Now) - 700 }, Simulation.Route([new(new(2500, 0), Hold: 30)])).Samples;
        var gone = flight[0].Time + 230;
        var home = flight[^1];
        world.Drones.Add(new("drone-1", "Florian 1", "Matrice 30T", new(54.13, 8.86), [.. flight.Where(sample => sample.Time < gone), .. Enumerable.Range(0, 60).Select(i => home with { Time = gone + 340 + 2 * i })]));
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.Shows(message => message.Idle.Title == "Keine Drohne in der Luft");
        Assert.DoesNotContain(message.Idle.Details, line => line.Contains("gelandet"));
    }

    [Fact]
    public async Task The_age_of_a_forecast_is_never_guessed_younger()
    {
        var world = new World { LastRun = 30 * 3600 };
        world.Drones.Add(Station.Drone(world, "tailwind", 100));
        await using var station = new Station(world);
        await station.Ready();
        var message = await station.ShowsDrone(view => view.ForecastRun is not null);
        var run = message.Drones[0].ForecastRun;
        Assert.Contains("Wind unbekannt, mit 12 m/s Gegenwind gerechnet", message.Drones[0].Details);
        world.MetaDown = true;
        world.Offset += 901;
        await Until(() => world.Count("v1/forecast") > 1, "loaded again", 20);
        await Task.Delay(1500);
        Assert.Equal(run, station.Services.GetRequiredService<WindService>().For(new(54.13, 8.86))!.Forecast.Run);
        // Noted with a clock that was days ahead: it is loaded again all the same
        station.Services.GetRequiredService<Database>().Execute("UPDATE forecast SET loaded_at = @0", world.Now + 400000);
        await using var again = new Station(world, station.Folder);
        var count = world.Count("v1/forecast");
        await again.Ready();
        await Until(() => world.Count("v1/forecast") > count, "future time is ignored");
    }

    [Fact]
    public async Task The_demo_runs_without_any_connection()
    {
        var world = new World();
        await using var station = new Station(world, demo: true);
        var client = station.NewClient();
        Assert.True((await client.Get("/api/session")).GetProperty("loggedIn").GetBoolean());
        await station.Shows(message => message.Idle.Title == "Keine Drohne in der Luft");
        await station.Services.GetRequiredService<Archive>().CatchUp(CancellationToken.None);
        var report = await client.Get("/api/report");
        Assert.Equal(48, report.GetProperty("flights").GetArrayLength());
        Assert.Equal(["schwächer als die anderen", "schwächer als die anderen"], report.GetProperty("batteries").EnumerateArray().Where(battery => battery.GetProperty("label").GetString() is "3" or "13").Select(battery => battery.GetProperty("state").GetString()));
        Assert.Empty(world.Requests);
    }
}
