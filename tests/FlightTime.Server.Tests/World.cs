using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Web;
using System.Xml.Linq;
using FlightTime.Core;

namespace FlightTime.Server.Tests;

public sealed record WorldDrone(string Id, string Name, string Model, GeoPoint Home, IReadOnlyList<Sample> Samples);

public sealed record DrawnZone(string Mission, string Title, string Description, List<GeoPoint> Ring, string? Layer = null, string? Colour = null, bool IsVisible = true);

/// <summary>
/// Stands in for UAV-BOS, Open-Meteo and the Einsatztagebuch. The program is the real one, it only talks to this instead of the
/// network. The clock of the program follows the one of UAV-BOS, so time can be turned forward here.
/// </summary>
public sealed class World : HttpMessageHandler
{
    public const string Key = "test-key-of-uav-bos";
    public const string Token = "test-token-of-the-diary";
    public const string Mission = "11111111-1111-4111-8111-111111111111";

    public List<WorldDrone> Drones { get; } = [];
    /// <summary>Drone -> serial numbers and cycles of its batteries. Drones that are not in here report none, as older ones do.</summary>
    public Dictionary<string, (string[] Serials, int Cycles)> Batteries { get; } = [];
    public (double Speed, int From)? MeasuredWind { get; set; }
    public double HomeNeed { get; set; }
    public double Offset { get; set; }
    public double Now => Clock.Seconds(DateTimeOffset.UtcNow) + Offset;
    /// <summary>UAV-BOS knows nothing newer than this.</summary>
    public double? DataEnd { get; set; }
    public HttpStatusCode? UavBosDown { get; set; }
    public bool WindDown { get; set; }
    public (double Speed, double From) Wind { get; set; } = (8, 300);
    public HashSet<string> Denied { get; } = [];
    public ConcurrentQueue<string> Requests { get; } = new();
    public ConcurrentDictionary<string, DrawnZone> Zones { get; } = new();
    /// <summary>Those that everybody sees.</summary>
    /// <summary>How often the program itself has hidden a line.</summary>
    public int Hides { get; private set; }
    public List<KeyValuePair<string, DrawnZone>> Shown => [.. Zones.Where(zone => zone.Value.IsVisible)];
    /// <summary>Name of the layers, their ids are "layer-1" and so on.</summary>
    public List<string> Layers { get; } = [];
    /// <summary>A UAV-BOS from before 2026-12-25 knows no PATCH and no layers.</summary>
    public bool IsOld { get; set; }
    /// <summary>The next lines are drawn, but the answer never arrives.</summary>
    public int LostAnswers { get; set; }
    public bool MissionEnded { get; set; }
    public bool MissionDeleted { get; set; }
    /// <summary>Requests to draw fail without an answer, and nothing is drawn.</summary>
    public bool DrawingFails { get; set; }
    /// <summary>So many seconds the history is behind the latest sample.</summary>
    public double HistoryLag { get; set; }
    /// <summary>This drone is missing in the list of devices.</summary>
    public string? Hidden { get; set; }
    /// <summary>Changes what UAV-BOS sends.</summary>
    public Func<Sample, Sample> Distort { get; set; } = sample => sample;
    public bool MetaDown { get; set; }
    /// <summary>Open-Meteo has no wind for places south of this latitude.</summary>
    public double NoWindBelow { get; set; } = -90;
    public double LastRun { get; set; } = 7200;
    public TimeSpan Delay { get; set; }
    public bool EntriesWanted { get; set; } = true;
    public ConcurrentQueue<JsonElement> Reports { get; } = new();
    public ConcurrentQueue<JsonElement> Entries { get; } = new();
    public List<object> DiaryFlights { get; } = [];
    private int elements;

    public int Count(string part) => Requests.Count(request => request.Contains(part));

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
    {
        var uri = request.RequestUri!;
        Requests.Enqueue($"{request.Method} {uri}");
        var response = uri.Host switch
        {
            "uavbos.test" => await UavBosAnswer(request, uri, stop),
            "diary.test" => await DiaryAnswer(request, uri, stop),
            _ => WeatherAnswer(uri)
        };
        response.Headers.Date = Clock.Date(Now);
        return response;
    }

    private static HttpResponseMessage Json(object content, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(content) };
    private static HttpResponseMessage Error(HttpStatusCode status) => Json(new { error = new { code = "x" } }, status);

    // ---- UAV-BOS ----
    private async Task<HttpResponseMessage> UavBosAnswer(HttpRequestMessage request, Uri uri, CancellationToken stop)
    {
        if (request.Headers.GetValues("X-API-Key").Single() != Key) return Error(HttpStatusCode.Unauthorized);
        await Task.Delay(Delay, stop);
        if (UavBosDown is { } status) return Error(status);
        var query = HttpUtility.ParseQueryString(uri.Query);
        HttpResponseMessage Page(IEnumerable<object> data)
        {
            var (list, limit, offset) = (data.ToList(), int.Parse(query["limit"]!), int.Parse(query["offset"]!));
            return Json(new { data = list.Skip(offset).Take(limit), page = new { limit, offset, has_more = list.Count > offset + limit } });
        }
        switch (uri.AbsolutePath.Trim('/').Split('/'))
        {
            case ["v1", "devices"]:
                return Page(Drones.Where(drone => drone.Id != Hidden).Select(drone => new { id = drone.Id, device_type = "drone", status = "active", name = drone.Name, display_name = (string?)null, model = new { id = "m", name = drone.Model } }));
            case ["v1", "devices", var id, "telemetry", "history"]:
                var (from, to) = (Clock.Seconds(DateTimeOffset.Parse(query["start"]!)), Clock.Seconds(DateTimeOffset.Parse(query["end"]!)));
                return Page(Samples(id).Where(sample => sample.Time >= from && sample.Time <= Math.Min(to, Now - HistoryLag)).Reverse().Select(sample => Telemetry(id, sample)));
            case ["v1", "devices", var id, "telemetry", "latest"]:
                return Samples(id).LastOrDefault() is { } latest ? Json(new { data = Telemetry(id, latest) }) : Error(HttpStatusCode.NotFound);
            case ["v1", "flightbooks"]:
                return Page(Drones.Where(drone => drone.Samples[^1].Time < Now).Select(drone => new { id = $"book-{drone.Id}", device = new { id = drone.Id }, started_at = Iso(drone.Samples[0].Time + 30), ended_at = Iso(drone.Samples[^1].Time) }));
            case ["v1", "missions"]:
                return Denied.Contains("missions:read") ? Error(HttpStatusCode.Forbidden) : Page(
                [
                    new { id = Mission, keyword = "Übung <Test>", city = "Musterstadt", status = MissionEnded ? "completed" : "active", started_at = Iso(Now - 600), ended_at = (string?)null },
                    new { id = "22222222-2222-4222-8222-222222222222", keyword = "Alt", city = "", status = "completed", started_at = Iso(Now - 9000), ended_at = (string?)Iso(Now - 8000) }
                ]);
            case ["v1", "missions", Mission, "map-elements", "import"] when request.Method == HttpMethod.Post:
                if (Denied.Contains("map_elements:write")) return Error(HttpStatusCode.Forbidden);
                if (DrawingFails) throw new HttpRequestException("no connection");
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(stop);
                var placemark = XDocument.Parse(body.GetProperty("kml").GetString()!).Descendants().Single(element => element.Name.LocalName == "Placemark");
                string Text(string name) => placemark.Descendants().First(element => element.Name.LocalName == name).Value;
                var ring = Text("coordinates").Split(' ').Select(pair => pair.Split(',').Select(number => double.Parse(number, CultureInfo.InvariantCulture)).ToArray()).Select(pair => new GeoPoint(pair[1], pair[0])).ToList();
                var element = $"element-{Interlocked.Increment(ref elements)}";
                Zones[element] = new(Mission, Text("name"), Text("description"), ring, body.Text("layer_id"));
                if (LostAnswers > 0)
                {
                    LostAnswers--;
                    throw new HttpRequestException("connection lost");
                }
                return Json(new { data = new { created = new[] { new { id = element, element_type = "polygon" } }, failed = Array.Empty<object>() } }, HttpStatusCode.Created);
            case ["v1", "missions", Mission, "map-elements"] when request.Method == HttpMethod.Get && !MissionDeleted:
                return Page(Zones.Select(zone => new { id = zone.Key, title = zone.Value.Title, description = zone.Value.Description }));
            case ["v1", "missions", Mission, "map-layers"] when !IsOld:
                if (Denied.Contains("map_elements:write")) return Error(HttpStatusCode.Forbidden);
                if (request.Method == HttpMethod.Post)
                {
                    Layers.Add((await request.Content!.ReadFromJsonAsync<JsonElement>(stop)).GetProperty("name").GetString()!);
                    return Json(new { data = new { id = $"layer-{Layers.Count}", map = new { id = "map" }, name = Layers[^1] } }, HttpStatusCode.Created);
                }
                return Json(new { data = Layers.Select((name, i) => new { id = $"layer-{i + 1}", map = new { id = "map" }, name, is_active = true }) });
            case ["v1", "missions", Mission, "map-elements", var changed] when request.Method == HttpMethod.Patch && !IsOld:
                if (DrawingFails) throw new HttpRequestException("no connection");
                if (!Zones.TryGetValue(changed, out var zone)) return Error(HttpStatusCode.NotFound);
                var change = await request.Content!.ReadFromJsonAsync<JsonElement>(stop);
                if (change.Text("title") is { } title) zone = zone with { Title = title };
                if (change.At("style").Text("color") is { } colour) zone = zone with { Colour = colour };
                if (change.TryGetProperty("is_visible", out var visible))
                {
                    zone = zone with { IsVisible = visible.GetBoolean() };
                    if (!zone.IsVisible) Hides++;
                }
                if (change.TryGetProperty("geometry", out var geometry)) zone = zone with { Ring = geometry.GetProperty("coordinates")[0].EnumerateArray().Select(point => new GeoPoint(point[1].GetDouble(), point[0].GetDouble())).ToList() };
                Zones[changed] = zone;
                if (LostAnswers <= 0) return Json(new { data = new { id = changed } });
                LostAnswers--;
                throw new HttpRequestException("connection lost");
            case ["v1", "missions", Mission, "map-elements", var id] when request.Method == HttpMethod.Delete:
                return Zones.TryRemove(id, out _) ? new(HttpStatusCode.NoContent) : Error(HttpStatusCode.NotFound);
            default:
                return Error(HttpStatusCode.NotFound);
        }
    }

    private IEnumerable<Sample> Samples(string id) => Drones.Single(drone => drone.Id == id).Samples.Where(sample => sample.Time <= Math.Min(Now, DataEnd ?? Now)).Select(Distort);

    private object Telemetry(string id, Sample sample)
    {
        var place = sample.Position is { } position ? Drones.Single(drone => drone.Id == id).Home.Move(position) : default;
        return new
        {
            serial_number = "TEST", recorded_at = Clock.Date(sample.Time).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"), battery = new { capacity_percent = sample.Percent, remaining_flight_time_s = sample.Remaining ?? 0,
                return_home_power_percent = HomeNeed > 0 ? HomeNeed + 9 : 0, landing_power_percent = 9,
                batteries = Batteries.TryGetValue(id, out var own) ? own.Serials.Select((serial, i) => new { index = i, serial_number = serial, capacity_percent = sample.Percent - i, voltage_v = 22.1, temperature_c = 28.0 + i, cycle_count = own.Cycles - i }).ToArray() : [] },
            speed = new { horizontal_mps = (double?)null, vertical_mps = (double?)null }, wind = new { speed_mps = MeasuredWind?.Speed, direction_deg = MeasuredWind?.From },
            altitude = new { height_m = sample.Height, elevation_m = sample.Height + 43.2 }, position = new { latitude = place.Latitude, longitude = place.Longitude, home_distance_m = sample.HomeDistance }
        };
    }

    private static string Iso(double time) => Clock.Date(time).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ");

    // ---- Open-Meteo ----
    private HttpResponseMessage WeatherAnswer(Uri uri)
    {
        if (WindDown) return Error(HttpStatusCode.ServiceUnavailable);
        if (uri.AbsolutePath.EndsWith("meta.json")) return MetaDown ? Error(HttpStatusCode.InternalServerError) : Json(new { last_run_initialisation_time = Math.Floor(Now - LastRun) });
        var query = HttpUtility.ParseQueryString(uri.Query);
        if (double.Parse(query["latitude"]!.Split(',')[0], CultureInfo.InvariantCulture) < NoWindBelow) return Error(HttpStatusCode.BadRequest);
        var first = query["start_date"] is { } day ? Clock.Seconds(DateTimeOffset.Parse(day + "T00:00:00Z")) : Math.Floor(Now / 3600) * 3600 - 7200;
        double[] Every(double value) => Enumerable.Repeat(value, 50).ToArray();
        var hourly = new Dictionary<string, double[]> { ["time"] = Enumerable.Range(0, 50).Select(hour => first + 3600.0 * hour).ToArray(), ["temperature_2m"] = Every(12), ["surface_pressure"] = Every(1013) };
        foreach (var height in new[] { 80, 120, 180 }) (hourly[$"wind_speed_{height}m"], hourly[$"wind_direction_{height}m"]) = (Every(Wind.Speed), Every(Wind.From));
        return Json(query["latitude"]!.Split(',').Select(_ => new { hourly }));
    }

    // ---- Einsatztagebuch ----
    private async Task<HttpResponseMessage> DiaryAnswer(HttpRequestMessage request, Uri uri, CancellationToken stop)
    {
        if (request.Headers.GetValues("X-API-Key").Single() != Token) return Error(HttpStatusCode.Unauthorized);
        switch (uri.AbsolutePath)
        {
            case "/api/v1/flugzeit/flights":
                return Json(new { success = true, data = new { flights = DiaryFlights } });
            case "/api/v1/flugzeit/drones":
                Reports.Enqueue(await request.Content!.ReadFromJsonAsync<JsonElement>(stop));
                return Json(new { success = true, message = "Operation successful" });
            case "/api/v1/flugzeit/entries":
                Entries.Enqueue(await request.Content!.ReadFromJsonAsync<JsonElement>(stop));
                return Json(new { success = true, data = new { entered = EntriesWanted } });
            default:
                return Error(HttpStatusCode.NotFound);
        }
    }
}
