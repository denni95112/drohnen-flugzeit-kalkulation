using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace FlightTime.Server.Tests;

public class AccessTests
{
    [Fact]
    public async Task Without_login_only_the_start_page_and_the_card_are_open()
    {
        await using var station = new Station();
        await station.Ready();
        var guest = station.NewClient();
        string[] open = ["/api/session", "/api/setup", "/api/login", "/api/logout", "/api/card", "/api/beschaeftigt"]; // the last one answers only to this computer itself
        var routes = station.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(route => route.RoutePattern.RawText!.StartsWith("/api")).ToList();
        Assert.True(routes.Count > 20);
        foreach (var route in routes.Where(route => !open.Contains(route.RoutePattern.RawText)))
        {
            var method = route.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods[0] ?? "GET";
            using var answer = await guest.SendAsync(new(new(method), route.RoutePattern.RawText!.Replace("{id}", "drone-1").Replace("{**path}", "x")) { Content = method == "GET" ? null : JsonContent.Create(new { }) });
            Assert.True(answer.StatusCode == HttpStatusCode.Unauthorized, $"{method} {route.RoutePattern.RawText}: {(int)answer.StatusCode}");
        }
        using var hub = await guest.PostAsync("/live-daten/negotiate?negotiateVersion=1", null);
        Assert.Equal(HttpStatusCode.Unauthorized, hub.StatusCode);
        Assert.False((await guest.Get("/api/session")).GetProperty("loggedIn").GetBoolean());
        Assert.Equal(3, (await guest.Get("/api/card")).GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task First_start_sets_the_password_once()
    {
        await using var station = new Station();
        var client = station.NewClient();
        Assert.False((await client.Get("/api/session")).GetProperty("setUp").GetBoolean());
        Assert.Contains("mindestens 8 Zeichen", await client.PostAsJsonAsync("/api/setup", new { password = "kurz" }).Refused());
        await client.Post("/api/setup", new { password = Station.Password });
        Assert.True((await client.Get("/api/session")).GetProperty("loggedIn").GetBoolean());
        Assert.Contains("schon ein Passwort", await station.NewClient().PostAsJsonAsync("/api/setup", new { password = "Anderes Passwort" }).Refused());
    }

    [Fact]
    public async Task A_new_password_ends_all_other_logins()
    {
        await using var station = new Station();
        var one = await station.Ready();
        var two = await station.Ready();
        await two.Get("/api/connection");
        Assert.Contains("stimmt nicht", await one.PutAsJsonAsync("/api/password", new { old = "falsch", password = "Neues Passwort" }).Refused());
        await one.Put("/api/password", new { old = Station.Password, password = "Neues Passwort" });
        await one.Get("/api/connection");
        Assert.Equal("Bitte melde dich an.", await two.GetAsync("/api/connection").Refused(401));
    }

    [Fact]
    public async Task A_new_password_also_ends_open_pages()
    {
        await using var station = new Station();
        var client = await station.Ready();
        using var login = await client.PostAsJsonAsync("/api/login", new { password = Station.Password });
        var connection = new HubConnectionBuilder().WithUrl("http://localhost/live-daten", options =>
        {
            options.HttpMessageHandlerFactory = _ => station.Server.CreateHandler();
            options.Transports = Microsoft.AspNetCore.Http.Connections.HttpTransportType.LongPolling;
            options.Headers["Cookie"] = login.Headers.GetValues("Set-Cookie").First().Split(';')[0];
        }).Build();
        var closed = new TaskCompletionSource();
        connection.Closed += _ => { closed.TrySetResult(); return Task.CompletedTask; };
        await connection.StartAsync();
        await client.Put("/api/password", new { old = Station.Password, password = "Neues Passwort" });
        await closed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Assert.ThrowsAsync<HttpRequestException>(() => connection.StartAsync());
    }

    [Fact]
    public async Task Guessing_the_password_is_stopped()
    {
        await using var station = new Station();
        await station.Ready();
        var guest = station.NewClient();
        for (var i = 0; i < 10; i++) Assert.Equal("Das Passwort stimmt nicht.", await guest.PostAsJsonAsync("/api/login", new { password = $"falsch {i}" }).Refused());
        Assert.Contains("Zu viele Versuche", await guest.PostAsJsonAsync("/api/login", new { password = Station.Password }).Refused());
    }

    [Fact]
    public async Task Requests_of_other_pages_are_refused()
    {
        await using var station = new Station();
        var client = await station.Ready();
        client.DefaultRequestHeaders.Remove("X-Requested-With");
        await client.PutAsJsonAsync("/api/flight", new { floor = 30 }).Refused(403);
    }

    [Fact]
    public async Task Key_and_token_never_leave_the_server_again()
    {
        await using var station = new Station();
        var client = await station.Ready(diary: true);
        var answer = await client.GetStringAsync("/api/connection");
        Assert.DoesNotContain(World.Key, answer);
        Assert.DoesNotContain(World.Token, answer);
        Assert.Contains("\"hasUavBosKey\":true", answer);
        // Not sent to another address either: it has to be entered again
        Assert.Contains("Trage auch den Key", await client.PutAsJsonAsync("/api/connection", new { uavBosUrl = "https://other.test" }).Refused());
        Assert.Contains("Trage auch das Token", await client.PutAsJsonAsync("/api/connection", new { diaryUrl = "https://other.test" }).Refused());
        Assert.Contains("uavbos.test", await client.GetStringAsync("/api/connection"));
        Assert.Contains("keine gültige Adresse", await client.PutAsJsonAsync("/api/connection", new { uavBosUrl = "file:///etc/passwd" }).Refused());
    }

    [Fact]
    public async Task Connections_are_checked_with_words()
    {
        var world = new World();
        world.Drones.Add(Station.Drone(world, "search", 40));
        world.Denied.Add("missions:read");
        await using var station = new Station(world);
        var client = await station.Ready(diary: true);
        var results = (await client.Post("/api/connection/test", new { })).EnumerateArray().Select(item => (item.GetProperty("name").GetString(), item.GetProperty("ok").GetBoolean(), item.GetProperty("text").GetString())).ToList();
        Assert.Equal([("Drohnen", true, "1 gefunden: Florian 1"), ("Messwerte", true, "abrufbar"), ("Flugbuch", true, "0 Flüge"), ("Missionen", false, "Dem Key fehlt das Recht missions:read."), ("Einsatztagebuch", true, "verbunden")], results);
    }

    [Fact]
    public async Task Incomplete_input_gets_an_answer()
    {
        await using var station = new Station();
        var client = await station.Ready();
        Assert.Equal("Die Eingabe ist unvollständig.", await client.PostAsync("/api/report/unlock", new StringContent("{\"type\":", System.Text.Encoding.UTF8, "application/json")).Refused(400));
        Assert.Equal("Diese Abfrage gibt es nicht.", await client.GetAsync("/api/anything").Refused(404));
    }
}
