using Epms.Kernel.Tenancy;

namespace Epms.Kernel.Time;

public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

internal sealed class SystemClock(TimeProvider time) : IClock
{
    public DateTimeOffset UtcNow => time.GetUtcNow();
}

/// <summary>Tenant time zone and working calendar (SDC-08). Working days/holidays are stubbed until M02.</summary>
public interface ICalendar
{
    TimeZoneInfo TimeZone { get; }
    DateTimeOffset ToTenantTime(DateTimeOffset utc);
    DateOnly Today { get; }
    bool IsWorkingDay(DateOnly day);
    DateOnly AddWorkingDays(DateOnly start, int days);
}

/// <summary>Supplies working-day rules. M02 replaces the stub with tenant calendars and holidays.</summary>
public interface IWorkingDayProvider
{
    bool IsWorkingDay(Guid tenantId, DateOnly day);
}

internal sealed class StubWorkingDayProvider : IWorkingDayProvider
{
    // KSA default weekend: Friday + Saturday.
    public bool IsWorkingDay(Guid tenantId, DateOnly day) => day.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday);
}

internal sealed class TenantCalendar(ITenantContext tenant, IClock clock, IWorkingDayProvider days) : ICalendar
{
    public TimeZoneInfo TimeZone =>
        tenant.Tenant is { } t && TimeZoneInfo.TryFindSystemTimeZoneById(t.TimeZone, out var tz) ? tz : TimeZoneInfo.Utc;

    public DateTimeOffset ToTenantTime(DateTimeOffset utc) => TimeZoneInfo.ConvertTime(utc, TimeZone);
    public DateOnly Today => DateOnly.FromDateTime(ToTenantTime(clock.UtcNow).DateTime);
    public bool IsWorkingDay(DateOnly day) => days.IsWorkingDay(tenant.TenantId, day);

    public DateOnly AddWorkingDays(DateOnly start, int count)
    {
        var d = start;
        var step = count >= 0 ? 1 : -1;
        for (var left = Math.Abs(count); left > 0;)
        {
            d = d.AddDays(step);
            if (IsWorkingDay(d)) left--;
        }
        return d;
    }
}
