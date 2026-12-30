using System.Text.Json;
using FlightTime.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FlightTime.Server.Tests;

using static ClientExtensions;

public class DiaryTests
{
    [Fact]
    public async Task Hint_to_turn_round_is_shown_and_entered_once()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", 225));
        await using var station = new Station(world);
        var client = await station.Ready(diary: true);
        await client.Put("/api/connection", new { diaryEntries = true });
        await station.ShowsDrone(view => view.State == FlightState.Red);
        await Until(() => !world.Entries.IsEmpty, "entry");
        Assert.Equal("", station.Services.GetRequiredService<DiaryService>().Problem);
        var report = world.Reports.Last();
        Assert.Equal(60, report.GetProperty("valid_seconds").GetInt32());
        var shown = Assert.Single(report.GetProperty("drones").EnumerateArray());
        Assert.Equal(("drone-1", "alarm", "Jetzt umkehren"), (shown.GetProperty("device_id").GetString(), shown.GetProperty("level").GetString(), shown.GetProperty("title").GetString()));
        await Task.Delay(5000);
        var entry = Assert.Single(world.Entries);
        Assert.Matches(@"^Flugzeit-Kalkulation, Florian 1: Jetzt umkehren \(Akku \d+ %, \d,\d km vom Startpunkt\)\.$", entry.GetProperty("text").GetString());
        // On the way home the hint is taken back
        world.Offset += 310;
        await Until(() => world.Reports.Last().GetProperty("drones").EnumerateArray().All(item => item.GetProperty("title").GetString() != "Jetzt umkehren"), "taken back", 25);
    }

    [Fact]
    public async Task The_diary_also_hears_that_nothing_flies_or_nobody_knows()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "tailwind", -900));
        await using var station = new Station(world);
        await station.Ready(diary: true);
        await Until(() => world.Reports.Any(report => !report.GetProperty("unseen").GetBoolean()), "report");
        Assert.All(world.Reports, report => Assert.Empty(report.GetProperty("drones").EnumerateArray()));
        world.UavBosDown = System.Net.HttpStatusCode.ServiceUnavailable;
        await Until(() => world.Reports.Last().GetProperty("unseen").GetBoolean(), "blind", 65);
    }

    [Fact]
    public async Task Battery_entered_at_the_take_off_is_used()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "upwind", 120));
        world.DiaryFlights.Add(new { device_id = "drone-1", battery = "5", started_at = Clock.Date(world.Now - 80).ToString("O") });
        world.DiaryFlights.Add(new { device_id = "unknown", battery = "6", started_at = Clock.Date(world.Now - 80).ToString("O") });
        await using var station = new Station(world);
        var client = await station.Ready(diary: true);
        await station.ShowsDrone(view => view.Battery == "5", 25);
        // Somebody corrects it here: the diary does not change it back
        await client.Post("/api/batteries", new { type = "M30T", label = "9" });
        var nine = (await client.Get("/api/entries")).GetProperty("batteries").EnumerateArray().Single(item => item.GetProperty("label").GetString() == "9").GetProperty("id").GetInt64();
        await client.Post("/api/drones/drone-1/battery", new { battery = nine });
        await Task.Delay(22000);
        Assert.Equal("9", station.Live.Snapshot().Message!.Drones[0].Battery);
    }

    [Fact]
    public async Task The_number_entered_at_the_take_off_is_learned_for_the_serial_number()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "upwind", 120));
        world.Batteries["drone-1"] = (["1581F000000A1B2", "1581F000000C3D4"], 20);
        world.DiaryFlights.Add(new { device_id = "drone-1", battery = "5", started_at = Clock.Date(world.Now - 80).ToString("O") });
        await using var station = new Station(world);
        await station.Ready(diary: true);
        await station.ShowsDrone(view => view is { Battery: "5", IsFound: true, NewBattery: null }, 25);
        var battery = Assert.Single(station.Services.GetRequiredService<BatteryBook>().All());
        Assert.Equal(("1581F000000A1B2+1581F000000C3D4", 20), (battery.Serials, battery.Cycles));
    }

    [Fact]
    public async Task A_wrong_token_is_told_in_words()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "upwind", 120));
        await using var station = new Station(world);
        var client = await station.Ready();
        await client.Put("/api/connection", new { diaryUrl = "diary.test", diaryToken = "wrong" });
        JsonElement answer = default;
        for (var i = 0; i < 100 && answer.ValueKind == default || answer.GetProperty("diaryProblem").GetString() == ""; i++)
        {
            await Task.Delay(100);
            answer = await client.Get("/api/connection");
        }
        Assert.Equal("Das Einsatztagebuch nimmt das Token nicht an.", answer.GetProperty("diaryProblem").GetString());
        Assert.Equal("https://diary.test", answer.GetProperty("diaryUrl").GetString());
    }
}
