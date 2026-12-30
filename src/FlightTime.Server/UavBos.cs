using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FlightTime.Core;

namespace FlightTime.Server;

public sealed record Drone(string Id, string Name, string Model)
{
    /// <summary>Null: there are no values for this model.</summary>
    public Aircraft? Type => Aircraft.ByModel(Model);
}

/// <summary>A sample as UAV-BOS sends it.</summary>
/// <param name="Height">Above the take-off point.</param>
public sealed record RawSample(double Time, double? Percent, double? Remaining, double? Latitude, double? Longitude, double? Height, double? HomeDistance, Measured? Measured = null)
{
    /// <summary>Without GPS a drone reports the position 0, 0.</summary>
    public GeoPoint? Place => Latitude is { } latitude && Longitude is { } longitude && (latitude != 0 || longitude != 0) ? new(latitude, longitude) : null;

    /// <summary>Without a position the distance 0 means unknown, too.</summary>
    public Sample ToSample(GeoPoint reference) => new(
        Time, Percent, Remaining > 0 ? Remaining : null, Place?.From(reference), Height, Place is null && HomeDistance == 0 ? null : HomeDistance, Measured);
}

/// <summary>Entry in the flight book of UAV-BOS.</summary>
public sealed record FlightBook(string Id, string Device, double Start, double End);

/// <summary>Running mission.</summary>
public sealed record Mission(string Id, string Name);

public interface IUavBos
{
    bool IsConfigured { get; }
    Task<IReadOnlyList<Drone>> Drones(CancellationToken stop);
    /// <returns>The oldest sample first.</returns>
    Task<IReadOnlyList<RawSample>> History(string device, double from, double to, CancellationToken stop);
    /// <returns>Null: never flown.</returns>
    Task<RawSample?> Latest(string device, CancellationToken stop);
    Task<IReadOnlyList<FlightBook>> FlightBooks(CancellationToken stop);
    Task<IReadOnlyList<Mission>> Missions(CancellationToken stop);
    /// <returns>IDs of the new elements on the map of the mission.</returns>
    /// <param name="layer">Null: on no layer of its own.</param>
    Task<IReadOnlyList<string>> DrawZone(string mission, ZoneLook look, IReadOnlyList<GeoPoint> line, MapLayer? layer, CancellationToken stop);
    /// <summary>Another line, text and colour for the same element.</summary>
    /// <param name="show">It was hidden by this program. If somebody else has hidden it, it stays like that.</param>
    /// <returns>False: somebody has deleted it, or this UAV-BOS can not change elements.</returns>
    Task<bool> ChangeZone(string mission, string element, ZoneLook look, IReadOnlyList<GeoPoint> line, bool show, CancellationToken stop);
    /// <returns>False: it is not there any more.</returns>
    Task<bool> HideZone(string mission, string element, CancellationToken stop);
    /// <summary>The layer with this name, a new one if there is none. The API can not delete layers, so there must be only one.</summary>
    Task<MapLayer> Layer(string mission, string name, string description, CancellationToken stop);
    /// <returns>IDs of the elements with this text in their description.</returns>
    Task<IReadOnlyList<string>> FindZones(string mission, string mark, CancellationToken stop);
    Task RemoveZone(string mission, string element, CancellationToken stop);
}

/// <summary>Another service gave no useful answer. The message never contains a key.</summary>
/// <param name="status">HTTP status, 0 without an answer.</param>
public sealed class ServiceException(string message, int status = 0) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>A layer of the map of a mission. An element must lie on the same map as its layer.</summary>
public sealed record MapLayer(string Id, string? Map);

/// <param name="Colour">#rrggbb</param>
public sealed record ZoneLook(string Title, string Description, string Colour, int Weight);

/// <summary>Reads from the API of UAV-BOS. Only what belongs to the zones and their layer is written there, and only if somebody switched it on.</summary>
public sealed class UavBos(HttpClient http, SettingsStore settings, Clock clock) : IUavBos
{
    private const int PageSize = 10000;

    public bool IsConfigured => settings.Current is { UavBosUrl: not "", UavBosKey: not "" };

    private async Task<JsonElement> Send(HttpMethod method, string path, object? content, int seconds, CancellationToken stop)
    {
        var (address, key) = (settings.Current.UavBosUrl, settings.Current.UavBosKey);
        using var request = new HttpRequestMessage(method, $"{address}/v1/{path}");
        request.Headers.TryAddWithoutValidation("X-API-Key", key);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (content is not null) request.Content = new StringContent(Json.Write(content), Encoding.UTF8, "application/json");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        var watch = Stopwatch.StartNew();
        try
        {
            using var response = await http.SendAsync(request, limit.Token);
            if (response.Headers.Date is { } date) clock.Observe(date, watch.Elapsed);
            if (!response.IsSuccessStatusCode) throw new ServiceException($"UAV-BOS antwortet mit HTTP {(int)response.StatusCode}", (int)response.StatusCode);
            if (response.StatusCode == HttpStatusCode.NoContent) return default;
            await using var body = await response.Content.ReadAsStreamAsync(limit.Token);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: limit.Token);
            return document.RootElement.Clone();
        }
        catch (Exception error) when (error is HttpRequestException or JsonException or IOException or UriFormatException or InvalidOperationException
                                          || (error is OperationCanceledException && !stop.IsCancellationRequested))
        {
            throw new ServiceException("UAV-BOS antwortet nicht");
        }
    }

    private async Task<List<JsonElement>> All(string path, int size, int seconds, CancellationToken stop)
    {
        var items = new List<JsonElement>();
        while (true)
        {
            var answer = await Send(HttpMethod.Get, $"{path}{(path.Contains('?') ? '&' : '?')}limit={size}&offset={items.Count}", null, seconds, stop);
            var page = answer.List("data");
            items.AddRange(page);
            if (page.Count == 0 || answer.At("page").At("has_more").ValueKind != JsonValueKind.True) return items;
        }
    }

    public async Task<IReadOnlyList<Drone>> Drones(CancellationToken stop) =>
        (from device in await All("devices", 1000, 15, stop)
         // One in maintenance can fly all the same, and nobody would see it here
         where device.Text("device_type") == "drone" && device.Text("status") is not ("decommissioned" or "retired") && device.Text("id") is not null
         let model = device.At("model").Text("name") ?? ""
         select new Drone(device.Text("id")!, device.Text("display_name") ?? device.Text("name") ?? model, model)).ToList();

    public async Task<IReadOnlyList<RawSample>> History(string device, double from, double to, CancellationToken stop)
    {
        var path = $"devices/{Uri.EscapeDataString(device)}/telemetry/history?start={Iso(from)}&end={Iso(to)}";
        var samples = (await All(path, PageSize, 20, stop)).Select(Read).OfType<RawSample>().ToList();
        samples.Reverse();
        return samples;
    }

    public async Task<RawSample?> Latest(string device, CancellationToken stop)
    {
        try
        {
            return Read((await Send(HttpMethod.Get, $"devices/{Uri.EscapeDataString(device)}/telemetry/latest", null, 6, stop)).At("data"));
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            return null;
        }
    }

    /// <summary>A sample as the API delivers it, null without a time.</summary>
    public static RawSample? Read(JsonElement sample)
    {
        if (sample.Time("recorded_at") is not { } time) return null;
        var (battery, altitude, position) = (sample.At("battery"), sample.At("altitude"), sample.At("position"));
        return new(time, battery.Number("capacity_percent"), battery.Number("remaining_flight_time_s"), position.Number("latitude"), position.Number("longitude"),
            altitude.Number("height_m"), position.Number("home_distance_m"), ReadMeasured(sample));
    }

    /// <summary>All of it can be missing, depending on the aircraft and its software.</summary>
    private static Measured? ReadMeasured(JsonElement sample)
    {
        var (battery, wind) = (sample.At("battery"), sample.At("wind"));
        var cells = battery.List("batteries");
        List<double> All(string name) => cells.Select(cell => cell.Number(name)).OfType<double>().ToList();
        var (percent, temperature, cycles) = (All("capacity_percent"), All("temperature_c"), All("cycle_count"));
        var serials = cells.Select(cell => cell.Text("serial_number")).OfType<string>().Order().ToList();
        // 0 stands for "not calculated", for example on the ground. The landing reserve is part of the value
        var need = battery.Number("return_home_power_percent") is > 0 and var home ? Math.Max(0, home - (battery.Number("landing_power_percent") ?? 0)) : (double?)null;
        var measured = new Measured(
            wind.Number("speed_mps") is { } speed && wind.Number("direction_deg") is { } from ? Wind.Vector(speed, from) : null, need,
            temperature.Count > 0 ? temperature.Min() : null, percent.Count > 1 ? percent.Max() - percent.Min() : null,
            serials.Count > 0 && serials.Count == cells.Count ? string.Join('+', serials) : null, cycles.Count > 0 ? (int)cycles.Max() : null);
        return measured == new Measured(null, null, null, null, null, null) ? null : measured;
    }

    public async Task<IReadOnlyList<FlightBook>> FlightBooks(CancellationToken stop) =>
        (from book in await All("flightbooks", 1000, 15, stop)
         let device = book.At("device").Text("id")
         let start = book.Time("started_at")
         let end = book.Time("ended_at")
         where book.Text("id") is not null && device is not null && end >= start && end - start < 24 * 3600
         select new FlightBook(book.Text("id")!, device, start.Value, end.Value)).ToList();

    public async Task<IReadOnlyList<Mission>> Missions(CancellationToken stop) =>
        (from mission in await All("missions", 1000, 15, stop)
         where mission.Text("id") is not null && mission.Text("status") is "active" or "paused" && mission.Text("ended_at") is null
         orderby mission.Text("started_at") descending
         let name = mission.Text("keyword") ?? "Mission ohne Stichwort"
         let city = mission.Text("city")
         select new Mission(mission.Text("id")!, city is null ? name : $"{name}, {city}")).ToList();

    private const double Fill = 0.1;

    /// <summary>A new element can only come as KML.</summary>
    public async Task<IReadOnlyList<string>> DrawZone(string mission, ZoneLook look, IReadOnlyList<GeoPoint> line, MapLayer? layer, CancellationToken stop)
    {
        XNamespace kml = "http://www.opengis.net/kml/2.2";
        var ring = string.Join(' ', line.Append(line[0]).Select(point => string.Create(CultureInfo.InvariantCulture, $"{point.Longitude:F6},{point.Latitude:F6}")));
        var document = new XElement(kml + "kml", new XElement(kml + "Document", new XElement(kml + "Placemark",
            new XElement(kml + "name", look.Title), new XElement(kml + "description", look.Description),
            // Colours are written alpha, blue, green, red
            new XElement(kml + "Style", new XElement(kml + "LineStyle", new XElement(kml + "color", $"ff{Turned(look.Colour)}"), new XElement(kml + "width", look.Weight)), new XElement(kml + "PolyStyle", new XElement(kml + "color", $"{(int)Math.Round(Fill * 255):x2}{Turned(look.Colour)}"))),
            new XElement(kml + "Polygon", new XElement(kml + "outerBoundaryIs", new XElement(kml + "LinearRing", new XElement(kml + "coordinates", ring)))))));
        var text = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + document.ToString(SaveOptions.DisableFormatting);
        var path = $"{Elements(mission)}/import";
        JsonElement answer;
        try
        {
            answer = await Send(HttpMethod.Post, path, layer is null ? new { kml = text } : new { kml = text, map_id = layer.Map, layer_id = layer.Id }, 12, stop);
        }
        catch (ServiceException error) when (layer is not null && error.Status is 400 or 404 or 422)
        {
            // The line is more important than its layer
            answer = await Send(HttpMethod.Post, path, new { kml = text }, 12, stop);
        }
        var created = answer.At("data").List("created").Select(element => element.Text("id")).OfType<string>().ToList();
        return created.Count > 0 ? created : throw new ServiceException("UAV-BOS hat keine Fläche angelegt", 422);
    }

    private static string Turned(string colour) => $"{colour[5..7]}{colour[3..5]}{colour[1..3]}";
    private static string Elements(string mission) => $"missions/{Uri.EscapeDataString(mission)}/map-elements";

    public Task<bool> ChangeZone(string mission, string element, ZoneLook look, IReadOnlyList<GeoPoint> line, bool show, CancellationToken stop)
    {
        var change = new Dictionary<string, object>
        {
            ["title"] = look.Title, ["description"] = look.Description,
            ["style"] = new { color = look.Colour, fill_color = look.Colour, fill_opacity = Fill, weight = look.Weight },
            ["geometry"] = new { type = "Polygon", coordinates = new[] { line.Append(line[0]).Select(point => new[] { Math.Round(point.Longitude, 6), Math.Round(point.Latitude, 6) }).ToArray() } }
        };
        if (show) change["is_visible"] = true;
        return Patch(mission, element, change, stop);
    }

    public Task<bool> HideZone(string mission, string element, CancellationToken stop) => Patch(mission, element, new { is_visible = false }, stop);

    private async Task<bool> Patch(string mission, string element, object change, CancellationToken stop)
    {
        try
        {
            await Send(HttpMethod.Patch, $"{Elements(mission)}/{Uri.EscapeDataString(element)}", change, 8, stop);
            return true;
        }
        catch (ServiceException error) when (error.Status is 404 or 405)
        {
            return false;
        }
    }

    public async Task<MapLayer> Layer(string mission, string name, string description, CancellationToken stop)
    {
        var path = $"missions/{Uri.EscapeDataString(mission)}/map-layers";
        static MapLayer? Read(JsonElement layer) => layer.Text("id") is { } id ? new(id, layer.At("map").Text("id")) : null;
        var known = (await Send(HttpMethod.Get, path, null, 12, stop)).List("data").Where(layer => layer.Text("name") == name && layer.At("is_active").ValueKind != JsonValueKind.False).Select(Read).FirstOrDefault();
        return known ?? Read((await Send(HttpMethod.Post, path, new { name, description }, 12, stop)).At("data")) ?? throw new ServiceException("UAV-BOS hat keine Ebene angelegt", 422);
    }

    public async Task<IReadOnlyList<string>> FindZones(string mission, string mark, CancellationToken stop) =>
        (from element in await All($"missions/{Uri.EscapeDataString(mission)}/map-elements", 1000, 12, stop)
         where element.Text("description")?.Contains(mark) == true && element.Text("id") is not null
         select element.Text("id")!).ToList();

    public async Task RemoveZone(string mission, string element, CancellationToken stop)
    {
        try
        {
            await Send(HttpMethod.Delete, $"missions/{Uri.EscapeDataString(mission)}/map-elements/{Uri.EscapeDataString(element)}", null, 8, stop);
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            // Somebody has deleted it by hand
        }
    }

    private static string Iso(double time) => Clock.Date(time).UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
}

/// <summary>Reads answers of other services: whatever is missing or has another type is null.</summary>
public static class JsonElementExtensions
{
    public static JsonElement At(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) ? value : default;

    public static List<JsonElement> List(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.Array } list ? [.. list.EnumerateArray()] : [];

    public static double? Number(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.Number } value ? value.GetDouble() : null;

    /// <summary>Null also for an empty text.</summary>
    public static string? Text(this JsonElement element, string name) =>
        element.At(name) is { ValueKind: JsonValueKind.String } value && value.GetString()!.Trim() is { Length: > 0 } text ? text : null;

    public static double? Time(this JsonElement element, string name) =>
        DateTimeOffset.TryParse(element.Text(name), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time) ? Clock.Seconds(time) : null;
}
