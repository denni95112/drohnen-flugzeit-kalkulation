using FlightTime.Core;

namespace FlightTime.Server;

/// <param name="Serials">Serial numbers of the battery or pair, null if it was only entered by hand.</param>
/// <param name="IsNamed">False: found by its serial number, nobody has given it a number yet.</param>
/// <param name="Factor">Known weakness, 1 = usual.</param>
public sealed record Battery(long Id, string Type, string Label, string? Serials, bool IsNamed, long? Cycles, double? CyclesOn, double Factor, bool Retired);

/// <summary>
/// Batteries and pairs of the unit. Since UAV-BOS delivers the serial numbers they are found by themselves. The number written on
/// a battery is given once, or learned when somebody enters it for a flight.
/// </summary>
public sealed class BatteryBook(Database database)
{
    private const string Columns = "SELECT id, type, label, serials, named, cycles, cycles_on, factor, retired FROM battery";

    private static Battery Read(Microsoft.Data.Sqlite.SqliteDataReader row) => new(
        row.GetInt64(0), row.GetString(1), row.GetString(2), row.Text(3), row.GetInt64(4) != 0, row.Whole(5), row.Number(6), row.Number(7) ?? 1, row.GetInt64(8) != 0);

    public List<Battery> All() => database.Query($"{Columns} ORDER BY type, named DESC, CAST(label AS INTEGER), label", Read);

    public Battery? Find(string serials) => database.First($"{Columns} WHERE serials = @0", Read, serials);

    /// <summary>"…1A2B + …3C4D", so that it can be found among the others.</summary>
    private static string Provisional(string serials) => string.Join(" + ", serials.Split('+').Select(serial => $"…{serial[Math.Max(0, serial.Length - 4)..]}"));

    /// <summary>The battery with these serial numbers, a new one if it is seen for the first time.</summary>
    public Battery Seen(Aircraft type, string serials, int? cycles, double time)
    {
        var known = Find(serials);
        if (known is null)
        {
            database.Execute("INSERT OR IGNORE INTO battery (type, label, serials, named, cycles, cycles_on) VALUES (@0, @1, @2, 0, @3, @4)", type.Id, Provisional(serials), serials, cycles, time);
            // Two batteries with the same last digits
            if (Find(serials) is null) database.Execute("INSERT INTO battery (type, label, serials, named, cycles, cycles_on) VALUES (@0, @1, @1, 0, @2, @3)", type.Id, serials, cycles, time);
            return Find(serials)!;
        }
        if (cycles > (known.Cycles ?? -1) && time > (known.CyclesOn ?? 0))
        {
            database.Execute("UPDATE battery SET cycles = @0, cycles_on = @1 WHERE id = @2", cycles, time, known.Id);
            return known with { Cycles = cycles, CyclesOn = time };
        }
        return known;
    }

    /// <summary>Somebody has entered this number for a flight with a battery that has none yet: from now on they are the same.</summary>
    public Battery Learn(Battery found, long entered)
    {
        var typed = database.First($"{Columns} WHERE id = @0", Read, entered);
        if (found.IsNamed || typed is null || typed.Serials is not null || typed.Type != found.Type) return found;
        Merge(found, typed);
        return Find(found.Serials!)!;
    }

    /// <summary>Gives a battery its number.</summary>
    public void Name(long id, string label)
    {
        var battery = database.First($"{Columns} WHERE id = @0", Read, id) ?? throw new InputException("Diesen Akku gibt es nicht.");
        var same = database.First($"{Columns} WHERE type = @0 AND label = @1 AND id <> @2", Read, battery.Type, label, id);
        if (same is { Serials: not null } || (same is not null && battery.Serials is null)) throw new InputException("Diese Nummer hat schon ein anderer Akku.");
        if (same is not null) Merge(battery, same);
        else database.Execute("UPDATE battery SET label = @0, named = 1 WHERE id = @1", label, id);
    }

    /// <summary>The one entered by hand keeps its number and its flights and gets the serial numbers.</summary>
    private void Merge(Battery found, Battery typed)
    {
        database.Execute("UPDATE battery_use SET battery = @0 WHERE battery = @1", typed.Id, found.Id);
        database.Execute("UPDATE part_battery SET battery = @0 WHERE battery = @1", typed.Id, found.Id);
        database.Execute("DELETE FROM battery WHERE id = @0", found.Id);
        database.Execute("UPDATE battery SET serials = @0, named = 1, cycles = @1, cycles_on = @2, retired = 0 WHERE id = @3", found.Serials, found.Cycles ?? typed.Cycles, found.CyclesOn ?? typed.CyclesOn, typed.Id);
    }
}
