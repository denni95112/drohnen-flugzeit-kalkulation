using System.Net.Http.Json;
using System.Text.Json;
using FlightTime.Core;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace FlightTime.Server.Tests;

/// <summary>The whole program with an empty database, connected to a <see cref="World"/>.</summary>
public sealed class Station : WebApplicationFactory<Program>
{
    public const string Password = "Testpasswort";
    public World World { get; }
    private readonly string folder;
    private readonly bool demo;

    public Station(World? world = null, string? folder = null, bool demo = false)
    {
        World = world ?? new();
        this.folder = folder ?? Directory.CreateTempSubdirectory("flugzeit-test-").FullName;
        this.demo = demo;
    }

    public string Folder => folder;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("Data", folder);
        if (demo) builder.UseSetting("Demo", "true");
        builder.ConfigureLogging(logging => logging.ClearProviders());
        builder.ConfigureTestServices(services =>
        {
            foreach (var name in new[] { nameof(UavBos), nameof(OpenMeteo), nameof(DiaryClient) })
                services.AddHttpClient(name).ConfigurePrimaryHttpMessageHandler(() => new Shared(World));
        });
    }

    /// <summary>The factory of the clients disposes its handlers, the world lives longer.</summary>
    private sealed class Shared(World world) : DelegatingHandler(world)
    {
        protected override void Dispose(bool disposing)
        {
        }
    }

    public HttpClient NewClient()
    {
        var client = CreateClient(new() { AllowAutoRedirect = false });
        client.DefaultRequestHeaders.Add("X-Requested-With", "test");
        return client;
    }

    /// <summary>With password and connections entered.</summary>
    public async Task<HttpClient> Ready(bool diary = false)
    {
        var client = NewClient();
        if (!Services.GetRequiredService<Login>().IsSetUp)
        {
            await client.Post("/api/setup", new { password = Password });
            await client.Put("/api/connection", new { uavBosUrl = "https://uavbos.test/v1/", uavBosKey = World.Key, diaryUrl = diary ? "https://diary.test" : "", diaryToken = diary ? World.Token : "", place = "54,13 8,86" });
        }
        else
        {
            await client.Post("/api/login", new { password = Password });
        }
        return client;
    }

    public LiveService Live => Services.GetRequiredService<LiveService>();

    /// <summary>Waits until the display fits, the program needs a second or two for every change.</summary>
    public async Task<LiveMessage> Shows(Func<LiveMessage, bool> condition, double seconds = 12)
    {
        LiveMessage? last = null;
        for (var i = 0; i < seconds * 10; i++)
        {
            last = Live.Snapshot().Message;
            if (last is not null && condition(last)) return last;
            await Task.Delay(100);
        }
        throw new TimeoutException("The display shows: " + Json.Write(last));
    }

    public Task<LiveMessage> ShowsDrone(Func<DroneView, bool> condition, double seconds = 12) => Shows(message => message.Drones.Any(condition), seconds);

    /// <summary>A drone whose flight of the demo began this many seconds ago.</summary>
    public static WorldDrone Drone(World world, string scenario, double ago, string id = "drone-1", string name = "Florian 1", double latitude = 54.13)
    {
        var flight = Scenario.All.Single(item => item.Id == scenario);
        return new(id, name, flight.Type.Name, new(latitude, 8.86), flight.Fly(Math.Floor(world.Now) - ago).Samples);
    }
}

internal static class ClientExtensions
{
    public static async Task<JsonElement> Read(this Task<HttpResponseMessage> request)
    {
        using var response = await request;
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {text}");
        return text == "" ? default : JsonDocument.Parse(text).RootElement;
    }

    public static Task<JsonElement> Get(this HttpClient client, string path) => client.GetAsync(path).Read();
    public static Task<JsonElement> Post(this HttpClient client, string path, object body) => client.PostAsJsonAsync(path, body).Read();
    public static Task<JsonElement> Put(this HttpClient client, string path, object body) => client.PutAsJsonAsync(path, body).Read();

    /// <summary>The request is refused with a text for the user.</summary>
    public static async Task<string> Refused(this Task<HttpResponseMessage> request, int status = 422)
    {
        using var response = await request;
        Assert.Equal(status, (int)response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error").GetString()!;
    }

    public static async Task Until(Func<bool> condition, string what, double seconds = 12)
    {
        for (var i = 0; i < seconds * 10; i++)
        {
            if (condition()) return;
            await Task.Delay(100);
        }
        throw new TimeoutException(what);
    }
}
