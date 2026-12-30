using System.Net.Http.Json;
using FlightTime.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FlightTime.Server.Tests;

public class ArchiveTests
{
    private static async Task<HttpClient> Finished(Station station)
    {
        var client = await station.Ready();
        await station.Shows(message => message.Idle.Title == "Keine Drohne in der Luft");
        await station.Services.GetRequiredService<Archive>().CatchUp(CancellationToken.None);
        return client;
    }

    [Fact]
    public async Task Finished_flight_is_kept_once_without_the_exact_place()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 4000));
        await using var station = new Station(world);
        var client = await Finished(station);
        var archive = station.Services.GetRequiredService<Archive>();
        await archive.CatchUp(CancellationToken.None);
        var database = station.Services.GetRequiredService<Database>();
        var (latitude, longitude) = Assert.Single(database.Query("SELECT latitude, longitude FROM recording", row => (row.GetDouble(0), row.GetDouble(1))));
        Assert.Equal((54.1, 8.9), (latitude, longitude));
        var recording = archive.Load(1)!;
        Assert.InRange(recording.Samples.Max(sample => sample.Position!.Value.Length), 4000, 5000);
        Assert.Equal("archive", recording.WindSource);

        // The same flight as before it was kept
        var original = Telemetry.SplitFlights(Telemetry.Clean(world.Drones[0].Samples))[0];
        Assert.Equal(original.Samples.Count, Assert.Single(recording.Flights()).Samples.Count);

        var report = await client.Get("/api/report");
        var way = Assert.Single(report.GetProperty("waysHome").EnumerateArray()).GetProperty("way");
        Assert.InRange(way.GetProperty("distance").GetDouble(), 4600, 4800);
        // Nobody could see it live, so it is no evidence
        Assert.Equal("noch 10 Flüge", report.GetProperty("proof")[0].GetProperty("verdict").GetString());

        var replay = await client.Get("/api/replay/flight-1-0?forecast=known");
        Assert.Contains("Archiv", replay.GetProperty("note").GetString());
        Assert.Contains(replay.GetProperty("steps").EnumerateArray(), step => step.GetProperty("state").GetString() == "red");
        Assert.Equal("Diesen Flug gibt es nicht.", await client.GetAsync("/api/replay/flight-1-7").Refused());
    }

    [Fact]
    public async Task Forecast_that_was_shown_counts_for_the_evaluation()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 300));
        await using var station = new Station(world);
        await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        world.Wind = (2, 90); // another forecast after the landing does not matter
        world.Offset += 3600;
        await station.Shows(message => message.Drones.Count == 0 && message.Idle.Title == "Keine Drohne in der Luft", 20);
        await station.Services.GetRequiredService<Archive>().CatchUp(CancellationToken.None);
        var recording = station.Services.GetRequiredService<Archive>().Load(1)!;
        Assert.Equal("live", recording.WindSource);
        Assert.Equal(8, recording.Wind![^1].Forecast!.At(recording.Start)!.Vectors[0].Length, 1e-6);
    }

    [Fact]
    public async Task A_way_home_that_used_more_than_calculated_locks_the_type()
    {
        var world = new World();
        // The battery is much too weak for the way back
        var flight = Simulation.Fly(new(Aircraft.M30T) { Wind = Wind.Vector(8, 270), Consumption = 1.9, Seed = 8, Start = Math.Floor(world.Now) - 4000 }, state => state.Time < 170 ? new(new(6000, 0), 15) : state.Distance < 5 ? new(Land: true) : new(Vec.Zero));
        world.Wind = (8, 270);
        world.Drones.Add(new("drone-1", "Florian 1", "Matrice 30T", new(54.13, 8.86), flight.Samples));
        // Another M30T takes off in 1000 s
        world.Drones.Add(Station.Drone(world, "tailwind", -1000, "drone-2", "Florian 2"));
        await using var station = new Station(world);
        var client = await Finished(station);
        var locks = (await client.Get("/api/report")).GetProperty("locks");
        Assert.Equal("M30T", Assert.Single(locks.EnumerateArray()).GetProperty("type").GetString());

        // It takes off: nothing that calms, only alarms
        world.Offset += 1100;
        var message = await station.Shows(message => message.Drones.Any(view => view.Id == "drone-2"), 40);
        Assert.Equal("Für diesen Typ gesperrt", message.Drones[0].Title);
        Assert.Empty(station.Live.Snapshot().Maps[0].Line);
        Assert.Null(station.Live.ZoneLine("drone-2", 120));

        Assert.Contains("mindestens 10 Zeichen", await client.PostAsJsonAsync("/api/report/unlock", new { type = "M30T", reason = "kurz" }).Refused());
        await client.Post("/api/report/unlock", new { type = "M30T", reason = "Akku war defekt und ist ausgemustert" });
        await station.Shows(message => message.Drones[0].Title.StartsWith("Umkehren") || message.Drones[0].Title.StartsWith("Bald"), 5);
        // Calculated again, the same way home does not lock again
        station.Services.GetRequiredService<Database>().Execute("DELETE FROM result");
        world.Offset += 3000;
        await station.Shows(message => message.Drones.Count == 0, 40);
        await station.Services.GetRequiredService<Archive>().CatchUp(CancellationToken.None);
        Assert.Empty((await client.Get("/api/report")).GetProperty("locks").EnumerateArray());
        Assert.NotEmpty((await client.Get("/api/report")).GetProperty("flights").EnumerateArray());
    }

    [Fact]
    public async Task Settings_that_are_changed_after_a_flight_do_not_hide_a_late_alarm()
    {
        var world = new World { Wind = (3, 270) };
        // It blows with 11 instead of 3 m/s
        var flight = Simulation.Fly(new(Aircraft.M30T) { Wind = Wind.Vector(11, 270), Seed = 8, Start = Math.Floor(world.Now) - 100 }, Simulation.Route([new(new(3200, 0), 15, 20)]));
        world.Drones.Add(new("drone-1", "Florian 1", "Matrice 30T", new(54.13, 8.86), flight.Samples));
        await using var station = new Station(world);
        var client = await station.Ready();
        // Strict at first, loosened during the flight: what counted on the way home is what matters
        await client.Put("/api/flight", new { minHeadwind = 13 });
        await station.ShowsDrone(view => view.Details.Any(line => line.Contains("mit 13 m/s Gegenwind")));
        await client.Put("/api/flight", new { minHeadwind = 7 });
        await station.ShowsDrone(view => view.Details.Any(line => line.Contains("mit 7 m/s Gegenwind")));
        world.Offset += 3600;
        await station.Shows(message => message.Drones.Count == 0 && message.Idle.Title == "Keine Drohne in der Luft", 20);
        await client.Put("/api/flight", new { minHeadwind = 13 });
        await station.Services.GetRequiredService<Archive>().CatchUp(CancellationToken.None);
        Assert.Single((await client.Get("/api/report")).GetProperty("locks").EnumerateArray());
    }

    [Fact]
    public async Task A_flight_without_wind_does_not_block_the_others()
    {
        var world = new World { NoWindBelow = 40 };
        world.Drones.Add(Station.Drone(world, "search", 9000, "drone-1", "Florian 1", 22.5));
        world.Drones.Add(Station.Drone(world, "tailwind", 4000, "drone-2", "Florian 2"));
        await using var station = new Station(world);
        var client = await Finished(station);
        var report = await client.Get("/api/report");
        Assert.Equal(2, report.GetProperty("flights").GetArrayLength());
        Assert.Equal("", report.GetProperty("progress").GetString());
    }

    [Fact]
    public async Task A_flight_whose_data_are_still_on_the_way_is_fetched_again_later()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 2000));
        world.DataEnd = world.Drones[0].Samples[0].Time + 400;
        await using var station = new Station(world);
        var client = await station.Ready();
        world.Offset += 1900; // nobody flies any more
        await station.Shows(message => message.Idle.Title == "Keine Drohne in der Luft" && message.Drones.Count == 0, 20);
        var archive = station.Services.GetRequiredService<Archive>();
        await archive.CatchUp(CancellationToken.None);
        Assert.Null(archive.Load(1));
        Assert.Contains("1 Flüge konnten noch nicht vollständig geholt werden", (await client.Get("/api/report")).GetProperty("progress").GetString());
    }

    [Fact]
    public async Task Flights_know_their_battery_by_its_serial_number()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "search", 4000));
        world.Batteries["drone-1"] = (["6QCDK7A00A1B2"], 170);
        await using var station = new Station(world);
        var client = await Finished(station);
        var report = await client.Get("/api/report");
        var (flight, battery) = (report.GetProperty("flights")[0], Assert.Single(report.GetProperty("batteries").EnumerateArray()));
        Assert.True(flight.GetProperty("isFound").GetBoolean());
        Assert.Equal(battery.GetProperty("id").GetInt64(), flight.GetProperty("battery").GetInt64());
        Assert.Equal((170, "bald an der DJI-Grenze", false), (battery.GetProperty("cycles").GetInt32(), battery.GetProperty("state").GetString(), battery.GetProperty("isNamed").GetBoolean()));
    }

    [Fact]
    public async Task Battery_is_assigned_and_near_its_limit()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "search", 4000));
        await using var station = new Station(world);
        var client = await Finished(station);
        await client.Post("/api/batteries", new { type = "M4T", label = "12", cycles = 190 });
        var report = await client.Get("/api/report");
        var battery = Assert.Single(report.GetProperty("batteries").EnumerateArray());
        Assert.Equal("bald an der DJI-Grenze", battery.GetProperty("state").GetString());
        await client.Post("/api/report/battery", new { recording = 1, part = 0, battery = battery.GetProperty("id").GetInt64() });
        report = await client.Get("/api/report");
        Assert.Equal(battery.GetProperty("id").GetInt64(), report.GetProperty("flights")[0].GetProperty("battery").GetInt64());
        Assert.Equal(1, report.GetProperty("batteries")[0].GetProperty("flights").GetInt32());
        await client.Post("/api/batteries", new { type = "M4T", label = "12", retired = true });
        Assert.Equal("ausgemustert", (await client.Get("/api/report")).GetProperty("batteries")[0].GetProperty("state").GetString());
        Assert.Contains("Nummer oder einen Namen", await client.PostAsJsonAsync("/api/batteries", new { type = "X", label = "1" }).Refused());
    }
}
