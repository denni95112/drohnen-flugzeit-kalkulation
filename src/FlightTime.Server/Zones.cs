using FlightTime.Core;

namespace FlightTime.Server;

/// <summary>
/// Draws the turn line into a mission of UAV-BOS, visible for everybody there and on the controllers. Off until somebody
/// chooses a mission for a drone. It stays the same element, so it does not flicker and nothing old is left behind. A line that
/// is no longer updated would soon be too large: every one is calculated for the end of its time, says until when it counts
/// and is hidden when there is no line any more.
/// </summary>
public sealed class ZoneDrawer(LiveService live, IUavBos uavBos, SettingsStore settings, Database database, Clock clock, ZoneStates states, ILogger<ZoneDrawer> log) : BackgroundService
{
    private const double Valid = 60;
    private const double Every = 20; // one request each, UAV-BOS allows about 60 in a minute for everything
    private const string LayerName = "Umkehrgrenzen";
    private const double Retry = 15;
    private const double ChoiceFor = 6 * 3600; // an old choice must not draw into the mission of last week
    private const double LostFor = 300; // so long an element without an answer is searched for
    private const string Description = "Erprobung, nur zum Mitlesen. Vorsichtig gerechnet. Es gelten die Warnungen von DJI und die Entscheidung des Piloten.";

    /// <param name="Mark">Written into the description, to find the element again if the answer was lost.</param>
    /// <param name="Id">Null: it is not known whether UAV-BOS has drawn it.</param>
    /// <param name="IsHidden">There is no line at the moment.</param>
    private sealed record Element(string Mark, string? Id, string Device, string Mission, double DrawnAt, bool IsHidden);

    private readonly Dictionary<string, MapLayer> layers = []; // by mission

    private readonly Dictionary<string, double> notBefore = []; // steady clock
    private readonly HashSet<string> isChecked = []; // drones whose mission was running at the first line of this flight

    private List<Element> Drawn() =>
        database.Query("SELECT mark, element, device, mission, drawn_at, hidden FROM drawn", row => new Element(row.GetString(0), row.Text(1), row.GetString(2), row.GetString(3), row.GetDouble(4), row.GetInt32(5) != 0));

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    await Update(stop);
                }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    log.LogError(error, "Umkehrgrenze in UAV-BOS");
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The program ends
        }
        // Nobody would update them any more
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        notBefore.Clear();
        await Remove(Drawn(), limit.Token);
    }

    private async Task Update(CancellationToken stop)
    {
        var now = clock.Now;
        var zones = settings.Current.Zones;
        var drawn = Drawn();
        // No longer chosen, or left over from the last run of the program
        foreach (var group in drawn.Where(element => zones.GetValueOrDefault(element.Device) != element.Mission).GroupBy(element => element.Device))
        {
            var isVisible = await Remove(group, stop);
            if (isVisible) states.Set(group.Key, "Eine alte Grenze steht noch in UAV-BOS. Sie gilt nicht mehr.", true);
            else if (!zones.ContainsKey(group.Key)) states.Clear(group.Key);
        }
        foreach (var (device, mission) in zones)
        {
            var own = drawn.Where(element => element.Device == device && element.Mission == mission).ToList();
            if (live.Zone(device, Valid) is not var (line, state))
            {
                isChecked.Remove(device);
                if (own.All(element => element.IsHidden)) continue;
                if (await Hide(own, stop)) states.Set(device, "Die letzte Grenze steht noch in UAV-BOS. Sie gilt nicht mehr.", true);
                else states.Set(device, "Zurzeit keine Grenze in UAV-BOS: Rot, keine Daten oder gelandet.");
                continue;
            }
            if (own.Any(element => element is { Id: not null, IsHidden: false } && Math.Abs(now - element.DrawnAt) < Every) || notBefore.GetValueOrDefault(device) > Clock.Steady) continue;
            if (!isChecked.Contains(device) && !await IsRunning(device, mission, now, stop)) continue;
            isChecked.Add(device);
            await Draw(device, mission, line, state, own, stop);
        }
    }

    /// <summary>The choice of an earlier operation ends with its mission.</summary>
    private async Task<bool> IsRunning(string device, string mission, double now, CancellationToken stop)
    {
        var used = database.First("SELECT t FROM zone_used WHERE device = @0", row => row.GetDouble(0), device);
        var isOld = used > 0 && now - used > ChoiceFor;
        try
        {
            if (!isOld && (await uavBos.Missions(stop)).Any(running => running.Id == mission)) return true;
        }
        catch (ServiceException error)
        {
            log.LogWarning("Laufende Missionen: {Message}", error.Message);
            return true; // unknown, drawing itself will tell
        }
        settings.Update(current => current with { Zones = current.Zones.Where(zone => zone.Key != device).ToDictionary() });
        states.Set(device, isOld ? "Die Wahl der Mission ist von einem früheren Einsatz. Wähle sie neu." : "Die gewählte Mission ist beendet. Wähle eine andere.", true);
        return false;
    }

    /// <summary>Nothing may be told that does not count any more. The element stays for the next line.</summary>
    /// <returns>True if a line is certainly still visible in UAV-BOS.</returns>
    private async Task<bool> Hide(List<Element> elements, CancellationToken stop)
    {
        var others = new List<Element>();
        var isVisible = false;
        foreach (var element in elements.Where(element => !element.IsHidden))
        {
            var key = $"hide {element.Mark}";
            if (element.Id is null) others.Add(element);
            else if (notBefore.GetValueOrDefault(key) > Clock.Steady) isVisible = true;
            else
                try
                {
                    if (await uavBos.HideZone(element.Mission, element.Id, stop)) database.Execute("UPDATE drawn SET hidden = 1 WHERE mark = @0", element.Mark);
                    else others.Add(element);
                    notBefore.Remove(key);
                }
                catch (ServiceException error)
                {
                    log.LogWarning("Umkehrgrenze ausblenden: {Message}", error.Message);
                    notBefore[key] = Clock.Steady + Retry;
                    isVisible = true;
                }
        }
        // Without an answer to the first drawing, or on a UAV-BOS that can not change anything
        return await Remove(others, stop) || isVisible;
    }

    private static ZoneLook Look(string name, FlightState state, double until, string mark) => state == FlightState.Yellow
        ? new($"{name}: bald umkehren, Grenze gültig bis {Clock.TimeOfDay(until)}", $"{Description} Kennung {mark}", "#d97700", 7)
        : new($"Umkehrgrenze {name}, gültig bis {Clock.TimeOfDay(until)}", $"{Description} Kennung {mark}", "#8f1a12", 4);

    /// <returns>Null: it goes without. A layer only makes it possible to switch all lines off at once.</returns>
    private async Task<MapLayer?> LayerOf(string mission, CancellationToken stop)
    {
        if (layers.TryGetValue(mission, out var known)) return known;
        try
        {
            return layers[mission] = await uavBos.Layer(mission, LayerName, "Bis hierhin reicht der Akku nach vorsichtiger Rechnung für den Rückweg. Aus der Drohnen Flugzeit Kalkulation.", stop);
        }
        catch (ServiceException error)
        {
            log.LogWarning("Ebene für die Umkehrgrenzen: {Message}", error.Message);
            return null;
        }
    }

    private async Task Draw(string device, string mission, IReadOnlyList<GeoPoint> line, FlightState state, List<Element> old, CancellationToken stop)
    {
        var now = clock.Now;
        notBefore[device] = Clock.Steady + Retry;
        var name = live.Known.FirstOrDefault(drone => drone.Id == device)?.Name ?? "Drohne";
        if (old.LastOrDefault(element => element.Id is not null) is { } same)
        {
            try
            {
                if (await uavBos.ChangeZone(mission, same.Id!, Look(name, state, now + Valid, same.Mark), line, same.IsHidden, stop))
                {
                    database.Execute("UPDATE drawn SET drawn_at = @0, hidden = 0 WHERE mark = @1", now, same.Mark);
                    Done(device, now);
                    await Remove(old.Where(element => element != same), stop);
                    return;
                }
                // Deleted by hand, or it can not be changed: a new one
            }
            catch (ServiceException error)
            {
                // The next try writes the same element again, nothing can be doubled
                Failed(device, error);
                return;
            }
        }
        var mark = $"FK-{Guid.NewGuid():N}"[..13];
        database.Execute("INSERT INTO drawn (mark, device, mission, drawn_at) VALUES (@0, @1, @2, @3)", mark, device, mission, now);
        try
        {
            var created = await uavBos.DrawZone(mission, Look(name, state, now + Valid, mark), line, await LayerOf(mission, stop), stop);
            database.Execute("UPDATE drawn SET element = @0 WHERE mark = @1", created[0], mark);
            for (var i = 1; i < created.Count; i++) database.Execute("INSERT INTO drawn (mark, element, device, mission, drawn_at) VALUES (@0, @1, @2, @3, @4)", $"{mark}-{i}", created[i], device, mission, now);
            Done(device, now);
        }
        catch (ServiceException error)
        {
            // Refused: certainly nothing was drawn. Without an answer it stays in the list and is searched for
            if (error.Status is >= 400 and < 500) database.Execute("DELETE FROM drawn WHERE mark = @0", mark);
            Failed(device, error);
            // The old one counts until its time has ended
            if (old.All(element => now - element.DrawnAt < Valid)) return;
        }
        // Only now the old ones, so that the map is never empty in between
        await Remove(old, stop);
    }

    private void Done(string device, double now)
    {
        database.Execute("INSERT OR REPLACE INTO zone_used (device, t) VALUES (@0, @1)", device, now);
        states.Set(device, $"Um {Clock.TimeOfDay(now)} Uhr in UAV-BOS gezeichnet.");
    }

    private void Failed(string device, ServiceException error)
    {
        log.LogWarning("Umkehrgrenze: {Message}", error.Message);
        states.Set(device, error.Status switch
        {
            403 => "Dem Key fehlt das Recht map_elements:write, oder die Mission gehört einer anderen Einheit.",
            404 => "Diese Mission gibt es nicht mehr.",
            _ => "UAV-BOS hat die Grenze nicht bestätigt."
        }, true);
    }

    /// <returns>True if an element is certainly still visible in UAV-BOS.</returns>
    private async Task<bool> Remove(IEnumerable<Element> elements, CancellationToken stop)
    {
        var isVisible = false;
        foreach (var element in elements.ToList())
        {
            var key = $"remove {element.Mark}";
            if (notBefore.GetValueOrDefault(key) > Clock.Steady)
            {
                isVisible |= element is { Id: not null, IsHidden: false };
                continue;
            }
            try
            {
                var ids = element.Id is not null ? [element.Id] : await Find(element, stop);
                foreach (var id in ids ?? []) await uavBos.RemoveZone(element.Mission, id, stop);
                // Not found: it can still appear, or it was never drawn
                if (ids is { Count: 0 } && Math.Abs(clock.Now - element.DrawnAt) < LostFor)
                {
                    notBefore[key] = Clock.Steady + Retry;
                    continue;
                }
                Forget(element);
            }
            catch (ServiceException error)
            {
                log.LogWarning("Alte Umkehrgrenze: {Message}", error.Message);
                if (element.Id is null && Math.Abs(clock.Now - element.DrawnAt) >= LostFor)
                {
                    Forget(element);
                    continue;
                }
                notBefore[key] = Clock.Steady + Retry; // stays in the list, next time again
                isVisible |= element is { Id: not null, IsHidden: false };
            }
            catch (OperationCanceledException)
            {
                return true; // removed after the next start
            }
        }
        return isVisible;

        void Forget(Element element)
        {
            database.Execute("DELETE FROM drawn WHERE mark = @0", element.Mark);
            notBefore.Remove($"remove {element.Mark}");
        }
    }

    /// <returns>Null: the mission is gone, and everything in it.</returns>
    private async Task<IReadOnlyList<string>?> Find(Element element, CancellationToken stop)
    {
        try
        {
            return await uavBos.FindZones(element.Mission, element.Mark, stop);
        }
        catch (ServiceException error) when (error.Status == 404)
        {
            return null;
        }
    }
}
