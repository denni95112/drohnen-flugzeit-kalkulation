using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using FlightTime.Core;

namespace FlightTime.Server;

/// <summary>A flight entered in the log of a running operation.</summary>
/// <param name="Battery">As typed at the take-off, null = nothing entered.</param>
public sealed record DiaryFlight(string Device, string? Battery, double TakeOff);

/// <summary>
/// The Einsatztagebuch: shows a hint to turn round in the log of the operation and on the situation monitor, and tells which
/// battery was entered at the take-off.
/// </summary>
public sealed class DiaryClient(HttpClient http, SettingsStore settings)
{
    public bool IsConfigured => settings.Current is { DiaryUrl: not "", DiaryToken: not "" };

    private async Task<JsonElement> Send(HttpMethod method, string path, object? content, CancellationToken stop)
    {
        using var request = new HttpRequestMessage(method, $"{settings.Current.DiaryUrl}/api/v1/flugzeit/{path}");
        request.Headers.TryAddWithoutValidation("X-API-Key", settings.Current.DiaryToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (content is not null) request.Content = new StringContent(Json.Write(content), Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            using var response = await http.SendAsync(request, limit.Token);
            if (!response.IsSuccessStatusCode)
            {
                throw new ServiceException((int)response.StatusCode switch
                {
                    401 => "Das Einsatztagebuch nimmt das Token nicht an",
                    404 => "Das Einsatztagebuch kennt die Schnittstelle noch nicht, dafür braucht es Version 1.1.8",
                    var status => $"Das Einsatztagebuch antwortet mit HTTP {status}"
                }, (int)response.StatusCode);
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(limit.Token));
            // An answer without content leaves it out
            return document.RootElement.At("data") is { ValueKind: not JsonValueKind.Undefined } data ? data.Clone() : default;
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException or UriFormatException or InvalidOperationException
                                          || (error is OperationCanceledException && !stop.IsCancellationRequested))
        {
            throw new ServiceException("Das Einsatztagebuch antwortet nicht");
        }
    }

    /// <summary>Flights of the running operations that are entered as started and not yet as landed.</summary>
    public async Task<IReadOnlyList<DiaryFlight>> Flights(CancellationToken stop) =>
        (from flight in (await Send(HttpMethod.Get, "flights", null, stop)).List("flights")
         let device = flight.Text("device_id")
         let start = flight.Time("started_at")
         where device is not null && start is not null
         select new DiaryFlight(device, flight.Text("battery"), start.Value)).ToList();

    /// <summary>
    /// Replaces what is known there about all flying drones, also with an empty list. It ends by itself when nothing follows,
    /// and then the log of an operation with a started drone says that the hints are missing.
    /// </summary>
    /// <param name="unseen">This program can not see whether a drone is flying.</param>
    public Task Report(IEnumerable<object> drones, bool unseen, int validSeconds, CancellationToken stop) =>
        Send(HttpMethod.Put, "drones", new { drones, unseen, valid_seconds = validSeconds }, stop);

    /// <param name="key">The same key is only entered once.</param>
    /// <returns>False: there is no running operation for this drone yet.</returns>
    public async Task<bool> AddEntry(string device, string text, string key, CancellationToken stop) =>
        (await Send(HttpMethod.Post, "entries", new { device_id = device, text, key }, stop)).At("entered").ValueKind != JsonValueKind.False;
}

public sealed class DiaryService(DiaryClient diary, LiveService live, SettingsStore settings, Database database, Clock clock, Notices notices, ILogger<DiaryService> log) : BackgroundService
{
    private const double Repeat = 10;
    private const double ReadEvery = 20;
    private const double EntryAgain = 25;
    private const int Valid = 60;

    private readonly Dictionary<string, double> entries = []; // key -> not before, infinity = entered

    /// <summary>Empty as long as all is well.</summary>
    public string Problem { get; private set; } = "";

    private void Tell(string problem)
    {
        if (problem != "" && Problem == "") log.LogWarning("{Message}", problem);
        Problem = problem;
        notices.Set("diary", problem == "" ? "" : $"Hinweise erscheinen nicht im Einsatztagebuch: {problem}");
    }

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        string? shown = null;
        double shownAt = 0, readAt = 0; // steady clock
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                if (!diary.IsConfigured)
                {
                    Tell(settings.Current.DiaryUrl != "" ? "Das Token fehlt." : "");
                    shown = null;
                    continue;
                }
                if (live.Snapshot().Message is not { } message) continue; // nothing is known, so the last report ends by itself
                var now = Clock.Steady;
                var flying = live.Flying();
                // Right after the start an empty list would take back a hint that is still true
                if (message.Unseen && flying.Count == 0 && shown is null && message.Problem is null) continue;
                var report = flying.Select(drone => new { device_id = drone.Drone.Id, name = drone.Drone.Name, level = drone.Words.Level, title = Title(drone), text = drone.Words.Value }).ToList();
                // The minutes in the text change all the time, so only a new state is sent at once
                var state = $"{message.Unseen} {string.Join('|', flying.Select(drone => $"{drone.Drone.Id} {drone.Words.Level} {drone.Status?.State}"))}";
                try
                {
                    if (state != shown || now - shownAt >= Repeat)
                    {
                        await diary.Report(report, message.Unseen, Valid, stop);
                        (shown, shownAt) = (state, now);
                    }
                    if (settings.Current.DiaryEntries)
                        foreach (var drone in flying.Where(drone => drone.Status?.State is FlightState.Red or FlightState.NoReturn or FlightState.Failure))
                            await Enter(drone, stop);
                    if (flying.Count > 0 && now - readAt >= ReadEvery)
                    {
                        readAt = now;
                        ReadBatteries(await diary.Flights(stop));
                    }
                    Tell("");
                }
                catch (ServiceException error)
                {
                    Tell($"{error.Message}.");
                    await Task.Delay(TimeSpan.FromSeconds(5), stop);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogError(error, "Einsatztagebuch");
                    await Task.Delay(TimeSpan.FromSeconds(5), stop);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends, the hints end by themselves
        }
    }

    /// <summary>Without the seconds: every change is read out there again.</summary>
    private static string Title(FlyingDrone drone) => drone.Status?.State == FlightState.NoData ? "Keine Daten" : drone.Words.Title;

    private async Task Enter(FlyingDrone drone, CancellationToken stop)
    {
        var state = drone.Status!.State;
        var key = $"{drone.Drone.Id} {drone.TakeOff:F0} {(state == FlightState.Failure ? "failure" : "red")}";
        if (entries.GetValueOrDefault(key, double.NegativeInfinity) > Clock.Steady) return;
        var distance = drone.Status.Distance is { } metres ? $", {Words.Distance(metres)} vom Startpunkt" : "";
        var text = $"Flugzeit-Kalkulation, {drone.Drone.Name}: {drone.Words.Title} (Akku {Words.Number(drone.Status.Percent)} %{distance}).";
        entries[key] = await diary.AddEntry(drone.Drone.Id, text, key, stop) ? double.PositiveInfinity : Clock.Steady + EntryAgain;
    }

    /// <summary>The battery entered at the take-off counts for this flight, unless somebody has chosen one here since then.</summary>
    private void ReadBatteries(IReadOnlyList<DiaryFlight> flights)
    {
        var drones = live.Known.ToDictionary(drone => drone.Id);
        var now = clock.Now;
        foreach (var flight in flights)
        {
            if (flight.Battery is not { Length: <= 30 } label || drones.GetValueOrDefault(flight.Device)?.Type is not { } type) continue;
            database.Execute("INSERT OR IGNORE INTO battery (type, label) VALUES (@0, @1)", type.Id, label);
            // A time in the future comes from a wrong clock or the change to winter time
            var changed = database.Execute("""
                INSERT INTO battery_use (device, t, battery) SELECT @0, @1, id FROM battery WHERE type = @2 AND label = @3
                AND NOT EXISTS (SELECT 1 FROM battery_use WHERE device = @0 AND t >= @1 AND t <= @4)
                """, flight.Device, Math.Min(flight.TakeOff, now), type.Id, label, now);
            if (changed > 0) live.Recalculate(flight.Device);
        }
    }
}
