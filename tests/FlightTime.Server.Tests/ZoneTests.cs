using System.Net.Http.Json;
using FlightTime.Core;
using Microsoft.Extensions.DependencyInjection;

namespace FlightTime.Server.Tests;

using static ClientExtensions;

public class ZoneTests
{
    private static async Task<(World, Station, HttpClient)> Start(double ago, string scenario = "tailwind")
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, scenario, ago));
        var station = new Station(world);
        var client = await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        await client.Put("/api/drones/drone-1/zone", new { mission = World.Mission });
        return (world, station, client);
    }

    /// <summary>In steps, otherwise the data would be too old for a moment.</summary>
    private static async Task PassTime(World world, Station station, double seconds)
    {
        for (; seconds > 0; seconds -= 12)
        {
            world.Offset += Math.Min(12, seconds);
            await Task.Delay(1500);
            await station.ShowsDrone(view => view.Age < 5);
        }
    }

    [Fact]
    public async Task Line_is_drawn_and_renewed()
    {
        var (world, station, client) = await Start(100, "search");
        await using var _ = station;
        Assert.Equal("Übung <Test>, Musterstadt", Assert.Single((await client.Get("/api/missions")).EnumerateArray()).GetProperty("name").GetString());
        await Until(() => world.Zones.Count == 1, "drawn");
        var first = world.Zones.Single();
        Assert.StartsWith("Umkehrgrenze Florian 1, gültig bis ", first.Value.Title);
        Assert.Equal(37, first.Value.Ring.Count);
        Assert.Equal(first.Value.Ring[0], first.Value.Ring[^1]);
        // Smaller than the line in the display, because it has to count for a while
        var home = new GeoPoint(54.13, 8.86);
        var shown = station.Live.Snapshot().Maps[0].Line.Average(point => new GeoPoint(point[0], point[1]).From(home).Length);
        Assert.True(first.Value.Ring.Average(point => point.From(home).Length) < shown);
        await station.Shows(message => message.Zones.GetValueOrDefault("drone-1") is { Failed: false } state && state.Text.EndsWith("Uhr in UAV-BOS gezeichnet."));

        // On a layer of its own, so that everybody can switch it off
        Assert.Equal(["Umkehrgrenzen"], world.Layers);
        Assert.Equal("layer-1", first.Value.Layer);

        await PassTime(world, station, 46);
        await Until(() => !world.Zones.Single().Value.Ring.SequenceEqual(first.Value.Ring), "renewed", 20);
        // The same element all the time: nothing flickers and nothing is left behind
        Assert.Equal(first.Key, world.Zones.Single().Key);
        Assert.Equal(37, world.Zones.Single().Value.Ring.Count);
        var writes = world.Requests.Where(request => !request.StartsWith("GET")).Select(request => request.Split(' ')[0]).ToList();
        Assert.Equal(["POST", "POST", "PATCH"], writes.Take(3)); // layer, line, change
        Assert.DoesNotContain("DELETE", writes);
        Assert.InRange(writes.Count(write => write == "PATCH"), 1, 4);

        // Somebody deletes it by hand: a new one
        world.Zones.Clear();
        await PassTime(world, station, 24);
        await Until(() => world.Zones.Count == 1, "drawn again", 20);
        Assert.Single(world.Layers);
    }

    /// <summary>Without PATCH and layers it goes as before.</summary>
    [Fact]
    public async Task Old_UAV_BOS_gets_a_new_line_every_time()
    {
        var world = new World { IsOld = true };
        world.Drones.Add(Station.Drone(world, "search", 100));
        await using var station = new Station(world);
        var client = await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        await client.Put("/api/drones/drone-1/zone", new { mission = World.Mission });
        await Until(() => world.Zones.Count == 1, "drawn");
        var first = world.Zones.Single().Key;
        await PassTime(world, station, 24);
        await Until(() => world.Zones.Count == 1 && !world.Zones.ContainsKey(first), "another one", 20);
    }

    /// <summary>What another person has hidden in UAV-BOS is not shown again by the next change.</summary>
    [Fact]
    public async Task Hidden_by_hand_stays_hidden()
    {
        var (world, station, _) = await Start(100, "search");
        await using var running = station;
        await Until(() => world.Zones.Count == 1, "drawn");
        var (key, zone) = world.Zones.Single();
        int hides;
        var attempts = 0;
        do
        {
            // On a slow computer the data can be too old for a moment while the clock jumps. Then the program itself hides
            // the line and may show it again, which says nothing about a line hidden by hand: once more
            hides = world.Hides;
            zone = world.Zones[key] = world.Zones[key] with { IsVisible = false };
            await PassTime(world, station, 24);
            await Until(() => !world.Zones.Single().Value.Ring.SequenceEqual(zone.Ring), "changed", 20);
        }
        while (world.Hides > hides && ++attempts < 4);
        Assert.Empty(world.Shown);
    }

    [Fact]
    public async Task Line_turns_yellow_and_disappears_at_red()
    {
        var (world, station, _) = await Start(80);
        await using var running = station;
        await Until(() => world.Zones.Count == 1, "drawn");
        var first = world.Zones.Single().Key;
        var colours = new HashSet<string>();
        // While the clock of the test jumps the line can be hidden for a moment, that is not the end
        bool IsRed() => station.Live.Snapshot().Message?.Drones[0].State == FlightState.Red;
        for (var i = 0; i < 30 && !IsRed(); i++)
        {
            await PassTime(world, station, 12);
            if (world.Shown is [{ Value.Colour: { } colour }] && colours.Add(colour) && colour == "#d97700") Assert.StartsWith("Florian 1: bald umkehren", world.Shown[0].Value.Title);
        }
        Assert.Contains("#d97700", colours);
        await station.ShowsDrone(view => view.State == FlightState.Red, 20);
        // Only hidden: the next line uses the same element
        await Until(() => world.Shown.Count == 0, "hidden");
        Assert.Equal(first, world.Zones.Single().Key);
        await station.Shows(message => message.Zones["drone-1"].Text.StartsWith("Zurzeit keine Grenze"));
    }

    [Fact]
    public async Task Line_disappears_when_the_program_ends_or_the_choice_is_taken_back()
    {
        var (world, station, client) = await Start(80);
        await Until(() => world.Zones.Count == 1, "drawn");
        await client.Put("/api/drones/drone-1/zone", new { mission = "" });
        await Until(() => world.Zones.IsEmpty, "taken back");
        await client.Put("/api/drones/drone-1/zone", new { mission = World.Mission });
        await Until(() => world.Zones.Count == 1, "drawn again", 25);
        await station.DisposeAsync();
        Assert.Empty(world.Zones);
    }

    [Fact]
    public async Task A_line_whose_answer_was_lost_is_found_and_removed()
    {
        var (world, station, client) = await Start(100, "search");
        await client.Put("/api/drones/drone-1/zone", new { mission = "" });
        await Until(() => world.Zones.IsEmpty, "empty");
        world.LostAnswers = 1;
        await client.Put("/api/drones/drone-1/zone", new { mission = World.Mission });
        await station.Shows(message => message.Notes.Any(note => note.Contains("Umkehrgrenze in UAV-BOS für Florian 1: UAV-BOS hat die Grenze nicht bestätigt")), 25);
        var lost = Assert.Single(world.Zones).Key;
        await Until(() => world.Zones.Count == 1 && !world.Zones.ContainsKey(lost), "replaced", 25);
        // The answer to a change is lost: the same element is simply written again
        world.LostAnswers = 1;
        await PassTime(world, station, 24);
        await Until(() => world.LostAnswers == 0, "changed", 20);
        await PassTime(world, station, 24);
        Assert.Single(world.Zones);
        await station.DisposeAsync();
        Assert.Empty(world.Zones);
    }

    [Fact]
    public async Task A_line_that_was_never_drawn_gives_no_warning_for_ever()
    {
        var (world, station, client) = await Start(100, "search");
        await using var _ = station;
        await client.Put("/api/drones/drone-1/zone", new { mission = "" });
        await Until(() => world.Zones.IsEmpty, "empty");
        world.DrawingFails = true;
        await client.Put("/api/drones/drone-1/zone", new { mission = World.Mission });
        await station.Shows(message => message.Notes.Any(note => note.Contains("nicht bestätigt")), 25);
        world.MissionDeleted = true;
        await client.Put("/api/drones/drone-1/zone", new { mission = "" });
        await station.Shows(message => message.Notes.Count == 0);
        await Task.Delay(5000);
        Assert.Empty(station.Live.Snapshot().Message!.Notes);
        Assert.Equal(0, station.Services.GetRequiredService<Database>().First("SELECT COUNT(*) FROM drawn", row => row.GetInt64(0)));
    }

    [Fact]
    public async Task The_choice_ends_with_the_mission()
    {
        var world = new World { MissionEnded = true };
        world.Drones.Add(Station.Drone(world, "tailwind", 60));
        await using var station = new Station(world);
        var client = await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        await client.Put("/api/drones/drone-1/zone", new { mission = World.Mission });
        await station.Shows(message => message.Notes.Any(note => note.Contains("Die gewählte Mission ist beendet")));
        Assert.Empty(world.Zones);
        Assert.Empty((await client.Get("/api/entries")).GetProperty("zones").EnumerateObject());
    }

    [Fact]
    public async Task A_missing_right_is_told_in_words()
    {
        var world = new World();
        world.Denied.UnionWith(["map_elements:write", "missions:read"]);
        world.Drones.Add(Station.Drone(world, "tailwind", 90));
        await using var station = new Station(world);
        var client = await station.Ready();
        await station.ShowsDrone(view => view.ForecastRun is not null);
        Assert.Equal("Dem Key fehlt das Recht missions:read.", await client.GetAsync("/api/missions").Refused());
        Assert.Equal("Diese Mission gibt es nicht.", await client.PutAsJsonAsync("/api/drones/drone-1/zone", new { mission = "../devices" }).Refused());
        await client.Put("/api/drones/drone-1/zone", new { mission = World.Mission });
        var message = await station.Shows(message => message.Zones.GetValueOrDefault("drone-1")?.Failed == true);
        Assert.Contains("map_elements:write", message.Zones["drone-1"].Text);
    }
}
