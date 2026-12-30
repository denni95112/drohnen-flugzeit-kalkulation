using FlightTime.Core;

namespace FlightTime.Server;

/// <summary>Everything that is entered on the settings page. Password, key and token never leave the server again.</summary>
public sealed record Settings
{
    public string PasswordHash { get; init; } = "";
    public string UavBosUrl { get; init; } = "";
    public string UavBosKey { get; init; } = "";
    public string DiaryUrl { get; init; } = "";
    public string DiaryToken { get; init; } = "";
    /// <summary>Also write the hint to turn round into the log of the operation.</summary>
    public bool DiaryEntries { get; init; }
    /// <summary>Usual place, only for the wind before a flight.</summary>
    public GeoPoint? Place { get; init; }
    public FlightSettings Flight { get; init; } = new();
    /// <summary>Drones that never carry more than 700 g. Only for the M300, a heavy load is assumed otherwise.</summary>
    public IReadOnlyList<string> LightPayload { get; init; } = [];
    /// <summary>Drone -> mission of UAV-BOS into which its line is drawn.</summary>
    public IReadOnlyDictionary<string, string> Zones { get; init; } = new Dictionary<string, string>();
}

public sealed class SettingsStore(Database database)
{
    private readonly Lock gate = new();
    private volatile Settings current = Json.Read<Settings>(database.First("SELECT value FROM setting WHERE name = 'settings'", row => row.GetString(0))) ?? new();

    public Settings Current => current;

    /// <summary>Called after every change.</summary>
    public event Action<Settings, Settings>? Changed;

    public Settings Update(Func<Settings, Settings> change)
    {
        Settings before, after;
        lock (gate)
        {
            before = current;
            after = change(before);
            database.Execute("INSERT OR REPLACE INTO setting (name, value) VALUES ('settings', @0)", Json.Write(after));
            current = after;
        }
        Changed?.Invoke(before, after);
        return after;
    }
}
