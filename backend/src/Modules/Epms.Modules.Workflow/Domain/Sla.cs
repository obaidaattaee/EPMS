namespace Epms.Modules.Workflow.Domain;

/// <summary>
/// SLA dates in tenant working days (SDC-08, BR-17). Due is the end of the working day <c>sla</c> working days after the start day; reminders at
/// due − 3 working days and on the due day; escalation level L at due + escalateAfter × L working days. Dates are tenant-local; storage is UTC.
/// </summary>
public static class SlaMath
{
    public static DateOnly AddWorkingDays(DateOnly start, int days, Func<DateOnly, bool> isWorkingDay)
    {
        var d = start;
        var step = days >= 0 ? 1 : -1;
        for (var left = Math.Abs(days); left > 0;)
        {
            d = d.AddDays(step);
            if (isWorkingDay(d)) left--;
        }
        return d;
    }

    /// <summary>Working days strictly after <paramref name="from"/> up to and including <paramref name="to"/> (0 when to ≤ from).</summary>
    public static int WorkingDaysBetween(DateOnly from, DateOnly to, Func<DateOnly, bool> isWorkingDay)
    {
        var n = 0;
        for (var d = from.AddDays(1); d <= to; d = d.AddDays(1)) if (isWorkingDay(d)) n++;
        return n;
    }

    /// <summary>A day that isn't a working day moves to the next working day (open decision B6).</summary>
    public static DateOnly NextWorkingDay(DateOnly d, Func<DateOnly, bool> isWorkingDay)
    {
        while (!isWorkingDay(d)) d = d.AddDays(1);
        return d;
    }

    public static DateOnly DueDay(DateOnly startDay, int slaDays, Func<DateOnly, bool> isWorkingDay) => AddWorkingDays(startDay, slaDays, isWorkingDay);

    /// <summary>End of the tenant-local day, as UTC.</summary>
    public static DateTimeOffset EndOfDay(DateOnly day, TimeZoneInfo tz)
    {
        var local = day.ToDateTime(new TimeOnly(23, 59, 59));
        return new DateTimeOffset(local, tz.GetUtcOffset(local)).ToUniversalTime();
    }

    public static DateOnly LocalDay(DateTimeOffset utc, TimeZoneInfo tz) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(utc, tz).DateTime);

    public sealed record Milestone(string Key, DateOnly Day, int EscalationLevel);

    /// <summary>The milestones of a task due on <paramref name="dueDay"/>: remind-3, remind-0, then escalation levels up to <paramref name="maxLevels"/>.</summary>
    public static IReadOnlyList<Milestone> Milestones(DateOnly dueDay, int? escalateAfterDays, int maxLevels, Func<DateOnly, bool> isWorkingDay)
    {
        var list = new List<Milestone>
        {
            new("remind-3", AddWorkingDays(dueDay, -3, isWorkingDay), 0),
            new("remind-0", dueDay, 0),
        };
        if (escalateAfterDays is { } n and > 0)
            for (var level = 1; level <= maxLevels; level++)
                list.Add(new($"esc-{level}", AddWorkingDays(dueDay, n * level, isWorkingDay), level));
        return list;
    }
}
