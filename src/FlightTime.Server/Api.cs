using System.Reflection;
using FlightTime.Core;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace FlightTime.Server;

/// <summary>Is this the demo with made-up flights?</summary>
public sealed record Mode(bool IsDemo);

public sealed record PasswordBody(string? Password, string? Old);
public sealed record WindBody(double? Speed);
public sealed record BatteryBody(long? Battery);
public sealed record ZoneBody(string? Mission);
public sealed record FlightBody(double? Floor, double? ReturnHeight, double? MinHeadwind, bool? ColdFloor, Dictionary<string, bool>? LightPayload);
public sealed record ConnectionBody(string? UavBosUrl, string? UavBosKey, string? DiaryUrl, string? DiaryToken, bool? DiaryEntries, string? Place);
public sealed record NewBatteryBody(string? Type, string? Label, int? Cycles, bool? Retired);
public sealed record NameBody(string? Label);
public sealed record AssignBody(long Recording, long Part, long? Battery);
public sealed record UnlockBody(string? Type, string? Reason);

/// <summary>Something the user can correct.</summary>
public sealed class InputException(string message) : Exception(message);

public static class Api
{
    public static readonly string Version = typeof(Api).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    /// <summary>Why the program must not be stopped right now, null if it may.</summary>
    private static string? Busy(LiveService live) => live.IsAnyFlying ? "Es fliegt eine Drohne. Aktualisiere nach der Landung." : null;

    public static void Map(WebApplication app)
    {
        var open = app.MapGroup("/api");
        open.MapGet("/session", (HttpContext context, Login login, Mode mode, Updates updates) =>
            new { version = Version, demo = mode.IsDemo, setUp = login.IsSetUp || mode.IsDemo, loggedIn = context.User.Identity?.IsAuthenticated == true, hasUpdate = !mode.IsDemo && context.User.Identity?.IsAuthenticated == true && updates.HasNew });
        open.MapPost("/setup", async (PasswordBody body, Login login, HttpContext context) =>
        {
            if (login.IsSetUp) throw new InputException("Es gibt schon ein Passwort. Melde dich damit an.");
            login.SetPassword(NewPassword(body.Password));
            await login.SignIn(context);
        });
        open.MapPost("/login", async (PasswordBody body, Login login, HttpContext context) =>
        {
            if (login.Check(context.Connection.RemoteIpAddress?.ToString() ?? "", body.Password ?? "") is { } problem) throw new InputException(problem);
            await login.SignIn(context);
        });
        open.MapPost("/logout", (HttpContext context) => context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme));
        // The card is printed and carries no secrets
        open.MapGet("/card", () => new
        {
            distances = Enumerable.Range(1, 5), Base = TurnCard.Base,
            rows = TurnCard.Winds.Select(wind => new { wind.UpTo, wind.PerKilometre, percent = Enumerable.Range(1, 5).Select(km => TurnCard.Percent(km, wind.PerKilometre)) })
        });

        open.MapGet("/beschaeftigt", (HttpContext context, LiveService live) => Updates.Busy(context, Busy(live)));

        var api = app.MapGroup("/api").RequireAuthorization();
        MapDrones(api);
        MapSettings(api);
        api.MapGet("/update", (Updates updates) => Results.Json(updates.View, Json.Options));
        // The restart takes a minute: never in the middle of an operation
        api.MapPost("/update", (UpdateBody body, Updates updates, LiveService live) => updates.Ask(body.Action, Busy(live)));
        MapReport(api);
        api.MapFallback("{**path}", () => Results.Json(new { error = "Diese Abfrage gibt es nicht." }, statusCode: 404));
    }

    private static Drone Known(LiveService live, string id) => live.Known.FirstOrDefault(drone => drone.Id == id) ?? throw new InputException("Diese Drohne gibt es nicht.");

    private static double Between(double? value, double lowest, double highest, string name) =>
        value >= lowest && value <= highest ? value.Value : throw new InputException($"{name}: Der Wert muss zwischen {Words.Number(lowest)} und {Words.Number(highest)} liegen.");

    private static string NewPassword(string? password) => password is { Length: >= 8 } ? password : throw new InputException("Das Passwort braucht mindestens 8 Zeichen.");

    // ---- Live page ----
    private static void MapDrones(RouteGroupBuilder api)
    {
        api.MapPost("/drones/{id}/wind", (string id, WindBody body, LiveService live, Database database, Clock clock) =>
        {
            database.Execute("INSERT INTO typed_wind (device, t, speed) VALUES (@0, @1, @2)", Known(live, id).Id, clock.Now, Between(body.Speed, 0, 40, "Wind in m/s"));
            live.Recalculate(id);
        });
        api.MapPost("/drones/{id}/battery", (string id, BatteryBody body, LiveService live, Database database, Clock clock) =>
        {
            var type = Known(live, id).Type?.Id;
            if (database.First("SELECT id FROM battery WHERE id = @0 AND type = @1 AND retired = 0", row => row.GetInt64(0), body.Battery, type) == 0) throw new InputException("Diesen Akku gibt es nicht.");
            database.Execute("INSERT OR REPLACE INTO battery_use (device, t, battery) VALUES (@0, @1, @2)", id, clock.Now, body.Battery);
            live.Recalculate(id);
        });
        api.MapPut("/drones/{id}/zone", (string id, ZoneBody body, LiveService live, SettingsStore settings, ZoneStates states, Database database, Clock clock) =>
        {
            Known(live, id);
            var mission = string.IsNullOrEmpty(body.Mission) ? null : Guid.TryParse(body.Mission, out _) ? body.Mission : throw new InputException("Diese Mission gibt es nicht.");
            settings.Update(current =>
            {
                var zones = current.Zones.Where(zone => zone.Key != id).ToDictionary();
                if (mission is not null) zones[id] = mission;
                return current with { Zones = zones };
            });
            database.Execute("INSERT OR REPLACE INTO zone_used (device, t) VALUES (@0, @1)", id, clock.Now);
            if (mission is null) states.Clear(id);
            else states.Set(id, "Die Grenze erscheint, sobald die Drohne fliegt.");
        });
        // Everything for the forms next to the map
        api.MapGet("/entries", (LiveService live, SettingsStore settings, BatteryBook batteries, Database database, Clock clock) => new
        {
            // found: battery in the drone by its serial number. battery: chosen after the last landing, for the next take-off
            drones = live.Known.Select(drone => new
            {
                found = live.Serials(drone.Id) is { } serials ? batteries.Find(serials)?.Id : null,
                drone.Id, drone.Name, type = drone.Type?.Id, drone.Model, light = settings.Current.LightPayload.Contains(drone.Id),
                battery = database.First("SELECT battery FROM battery_use WHERE device = @0 AND t > @1 ORDER BY t DESC LIMIT 1", row => (long?)row.GetInt64(0), drone.Id, Math.Max(clock.Now - 1800, live.FlownUntil(drone.Id) + 30))
            }),
            batteries = batteries.All().Where(battery => !battery.Retired).Select(battery => new { battery.Id, battery.Type, battery.Label }),
            flight = settings.Current.Flight, zones = settings.Current.Zones
        });
        api.MapGet("/missions", async (IUavBos uavBos, CancellationToken stop) =>
        {
            try
            {
                return await uavBos.Missions(stop);
            }
            catch (ServiceException error)
            {
                throw new InputException(error.Status == 403 ? "Dem Key fehlt das Recht missions:read." : $"{error.Message}.");
            }
        });
        api.MapPut("/flight", (FlightBody body, SettingsStore settings, LiveService live) => settings.Update(current =>
        {
            var flight = current.Flight;
            if (body.Floor is not null) flight = flight with { Floor = Between(body.Floor, FlightSettings.LowestFloor, 60, "Mindestakku") };
            if (body.ReturnHeight is not null) flight = flight with { ReturnHeight = Between(body.ReturnHeight, 20, 200, "Rückkehrhöhe") };
            if (body.MinHeadwind is not null) flight = flight with { MinHeadwind = Between(body.MinHeadwind, 5, 15, "Gegenwind") };
            if (body.ColdFloor is { } cold) flight = flight with { ColdFloor = cold };
            var light = current.LightPayload.ToHashSet();
            foreach (var (id, isLight) in body.LightPayload ?? [])
            {
                if (isLight) light.Add(Known(live, id).Id);
                else light.Remove(id);
            }
            return current with { Flight = flight, LightPayload = [.. light] };
        }).Flight);
    }

    // ---- Settings ----
    private static string Address(string text, string name)
    {
        var address = text.Trim().TrimEnd('/');
        if (address == "") return "";
        if (!address.Contains("://")) address = "https://" + address;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" && uri.UserInfo == "" && uri.Query == "" ? address : throw new InputException($"{name}: Das ist keine gültige Adresse.");
    }

    /// <summary>"54,13 8,85" or "54.13, 8.85".</summary>
    private static GeoPoint? Place(string text)
    {
        if (text.Trim() == "") return null;
        var numbers = System.Text.RegularExpressions.Regex.Matches(text, @"-?\d+(?:[.,]\d+)?").Select(match => double.Parse(match.Value.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture)).ToList();
        return numbers is [>= -90 and <= 90, >= -180 and <= 180] ? new(numbers[0], numbers[1]) : throw new InputException("Standort: Trage Breite und Länge ein, zum Beispiel 54,13 8,85.");
    }

    private static void MapSettings(RouteGroupBuilder api)
    {
        // Key and token are only shown as "entered"
        api.MapGet("/connection", (SettingsStore settings, Mode mode, DiaryService diary) => new
        {
            settings.Current.UavBosUrl, hasUavBosKey = settings.Current.UavBosKey != "", settings.Current.DiaryUrl, hasDiaryToken = settings.Current.DiaryToken != "", settings.Current.DiaryEntries,
            diaryProblem = diary.Problem, place = settings.Current.Place is { } place ? $"{Words.Number(place.Latitude, 3)} {Words.Number(place.Longitude, 3)}" : "", mode.IsDemo
        });
        api.MapPut("/connection", (ConnectionBody body, SettingsStore settings, Mode mode) =>
        {
            if (mode.IsDemo) throw new InputException("In der Vorführung lassen sich keine Verbindungen eintragen.");
            settings.Update(current =>
            {
                var uavBosUrl = body.UavBosUrl is null ? current.UavBosUrl : System.Text.RegularExpressions.Regex.Replace(Address(body.UavBosUrl, "UAV-BOS"), "/(v1|docs)$", "");
                var diaryUrl = body.DiaryUrl is null ? current.DiaryUrl : Address(body.DiaryUrl, "Einsatztagebuch");
                // A key is never sent to another address than the one for which it was entered
                if (uavBosUrl != "" && uavBosUrl != current.UavBosUrl && current.UavBosKey != "" && string.IsNullOrWhiteSpace(body.UavBosKey)) throw new InputException("Die Adresse ist neu. Trage auch den Key noch einmal ein.");
                if (diaryUrl != "" && diaryUrl != current.DiaryUrl && current.DiaryToken != "" && string.IsNullOrWhiteSpace(body.DiaryToken)) throw new InputException("Die Adresse ist neu. Trage auch das Token noch einmal ein.");
                return current with
                {
                    UavBosUrl = uavBosUrl, UavBosKey = !string.IsNullOrWhiteSpace(body.UavBosKey) ? body.UavBosKey.Trim() : uavBosUrl == current.UavBosUrl ? current.UavBosKey : "",
                    DiaryUrl = diaryUrl, DiaryToken = !string.IsNullOrWhiteSpace(body.DiaryToken) ? body.DiaryToken.Trim() : diaryUrl == current.DiaryUrl ? current.DiaryToken : "",
                    DiaryEntries = body.DiaryEntries ?? current.DiaryEntries, Place = body.Place is null ? current.Place : Place(body.Place)
                };
            });
        });
        api.MapPost("/connection/test", async (IUavBos uavBos, DiaryClient diary, SettingsStore settings, LiveService live, CancellationToken stop) =>
        {
            live.ReadList();
            var results = new List<object>();
            if (uavBos.IsConfigured)
            {
                await Try("Drohnen", "devices:read", async () => (await uavBos.Drones(stop)) switch
                {
                    [] => throw new ServiceException("Es kommen keine Drohnen, prüfe die Rechte des Keys"),
                    var drones => $"{drones.Count} gefunden: {string.Join(", ", drones.Select(drone => drone.Type is null ? $"{drone.Name} (Typ ohne Werte)" : drone.Name))}"
                });
                await Try("Messwerte", "telemetry:read", async () =>
                {
                    foreach (var drone in await uavBos.Drones(stop)) await uavBos.Latest(drone.Id, stop);
                    return "abrufbar";
                });
                await Try("Flugbuch", "flightbooks:read", async () => $"{(await uavBos.FlightBooks(stop)).Count} Flüge");
                await Try("Missionen", "missions:read", async () => $"{(await uavBos.Missions(stop)).Count} laufende");
            }
            if (diary.IsConfigured) await Try("Einsatztagebuch", "", async () => (await diary.Flights(stop)).Count is var count && count == 0 ? "verbunden" : $"verbunden, {count} Drohnen in der Luft");
            else if (settings.Current.DiaryUrl != "") results.Add(new { name = "Einsatztagebuch", ok = false, text = "Das Token fehlt." });
            return results;

            async Task Try(string name, string scope, Func<Task<string>> run)
            {
                try
                {
                    results.Add(new { name, ok = true, text = await run() });
                }
                catch (ServiceException error)
                {
                    results.Add(new { name, ok = false, text = error.Status switch { 403 when scope != "" => $"Dem Key fehlt das Recht {scope}.", 401 when scope != "" => "UAV-BOS nimmt den Key nicht an.", _ => $"{error.Message}." } });
                }
            }
        });
        api.MapPut("/password", async (PasswordBody body, Login login, HttpContext context, Mode mode) =>
        {
            if (mode.IsDemo) throw new InputException("In der Vorführung gibt es kein Passwort.");
            if (login.Check(context.Connection.RemoteIpAddress?.ToString() ?? "", body.Old ?? "") is { } problem) throw new InputException($"Bisheriges Passwort: {problem}");
            login.SetPassword(NewPassword(body.Password));
            await login.SignIn(context);
        });
    }

    // ---- Evaluation and replay ----
    private static void MapReport(RouteGroupBuilder api)
    {
        api.MapGet("/report", (Archive archive, BatteryBook batteries, Database database) => Report.Create(archive, batteries, database));
        api.MapPut("/batteries/{id:long}", (long id, NameBody body, BatteryBook batteries, Archive archive) =>
        {
            batteries.Name(id, body.Label?.Trim() is { Length: > 0 and <= 30 } label ? label : throw new InputException("Trage eine Nummer oder einen Namen ein."));
            archive.UpdateFactors();
        });
        api.MapPost("/report/battery", (AssignBody body, Database database, Archive archive) =>
        {
            // 0 = certainly none of the known ones, null = as chosen during the flight
            if (body.Battery is { } battery) database.Execute("INSERT OR REPLACE INTO part_battery (recording, part, battery) VALUES (@0, @1, @2)", body.Recording, body.Part, battery);
            else database.Execute("DELETE FROM part_battery WHERE recording = @0 AND part = @1", body.Recording, body.Part);
            archive.UpdateFactors();
        });
        api.MapPost("/report/unlock", (UnlockBody body, Database database, Clock clock, LiveService live) =>
        {
            var reason = body.Reason?.Trim() ?? "";
            if (reason.Length < 10) throw new InputException("Schreibe kurz auf, was die Ursache war (mindestens 10 Zeichen).");
            database.Execute("UPDATE type_lock SET reason = @0, unlocked_at = @1 WHERE type = @2 AND unlocked_at IS NULL", reason[..Math.Min(1000, reason.Length)], clock.Now, body.Type);
            live.Recalculate();
        });
        api.MapPost("/batteries", (NewBatteryBody body, Database database, Clock clock, Archive archive) =>
        {
            var label = body.Label?.Trim() ?? "";
            if (Aircraft.ById(body.Type) is not { } type || label.Length is 0 or > 30) throw new InputException("Wähle den Typ und trage eine Nummer oder einen Namen ein.");
            database.Execute("INSERT OR IGNORE INTO battery (type, label) VALUES (@0, @1)", type.Id, label);
            if (body.Cycles is { } cycles) database.Execute("UPDATE battery SET cycles = @0, cycles_on = @1 WHERE type = @2 AND label = @3", (int)Between(cycles, 0, 2000, "Zyklen"), clock.Now, type.Id, label);
            database.Execute("UPDATE battery SET retired = @0 WHERE type = @1 AND label = @2", body.Retired == true ? 1 : 0, type.Id, label);
            archive.UpdateFactors();
        });
        api.MapGet("/replay", (Archive archive) => ReplayBuilder.Choices(archive));
        api.MapGet("/replay/{id}", (string id, string? forecast, double? floor, bool? light, Archive archive) =>
            ReplayBuilder.Create(id, archive, Enum.TryParse<ReplayForecast>(forecast, true, out var kind) ? kind : ReplayForecast.Known, floor is null ? null : Between(floor, FlightSettings.LowestFloor, 60, "Mindestakku"), light)
            ?? throw new InputException("Diesen Flug gibt es nicht."));
    }
}
