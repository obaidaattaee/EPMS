using System.Text.Json;
using Epms.Kernel.Api;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Exc.Contracts;
using Epms.Modules.Exc.Domain;
using Epms.Modules.Exc.Infrastructure;
using Epms.Modules.Iam.Contracts;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Exc.Application;

/// <summary>Who may do what (SDC-23: permissions and relationships, never role names).</summary>
internal sealed class ExcAccess(ICurrentUser me, IPermissionService permissions)
{
    public Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    public Guid? MeOrNull => Guid.TryParse(me.UserId, out var id) ? id : null;
    public string Language => me.PreferredLanguage == "ar" ? "ar" : "en";
    public bool SeesAll => permissions.HasAnyScope(ExcPermissions.View, Scope.All);
    public bool CanRequest => permissions.Has(ExcPermissions.Request);
    public bool CanApprove => permissions.Has(ExcPermissions.Approve);
    public bool CanManage => permissions.HasAnyScope(ExcPermissions.Manage, Scope.All);
    public bool CanRevoke => permissions.HasAnyScope(ExcPermissions.Revoke, Scope.All);
    public bool CanConfigure => permissions.Has(ExcPermissions.Configure);
    public bool CanSeeRules => CanConfigure || SeesAll;
}

/// <summary>M07 notifications on an exception, one request per recipient language (placeholders are localised).</summary>
internal sealed class ExcNotifier(INotifier notifier, IUserDirectory users, ITenantContext tenant)
{
    public async Task RaiseAsync(string eventKey, IEnumerable<Guid> recipients, ExceptionRecord e, string documentTitleEn, string? documentTitleAr,
        string dedupKey, Func<string, Dictionary<string, string>>? extra, CancellationToken ct)
    {
        var ids = recipients.Distinct().ToList();
        if (ids.Count == 0) return;
        var fallback = tenant.Tenant?.DefaultLanguage == "ar" ? "ar" : "en";
        var langs = (await users.GetManyAsync(ids, ct)).ToDictionary(p => p.Id, p => p.PreferredLanguage is "ar" or "en" ? p.PreferredLanguage! : fallback);
        foreach (var group in ids.GroupBy(id => langs.GetValueOrDefault(id, fallback)))
        {
            var lang = group.Key;
            var placeholders = new Dictionary<string, string>
            {
                ["exception.id"] = e.Code, ["document.id"] = e.DocumentCode,
                ["document.title"] = lang == "ar" ? documentTitleAr ?? documentTitleEn : documentTitleEn,
                // The exception object has no title source in M07: the templates' {{document.title}} is the document it is about (FS-M07-2).
                ["subject.title_en"] = documentTitleEn, ["subject.title_ar"] = documentTitleAr ?? documentTitleEn,
            };
            if (extra is not null) foreach (var (k, v) in extra(lang)) placeholders[k] = v;
            await notifier.RaiseAsync(new NotificationRequest(eventKey, group.ToList(), new NotificationObject("exception", e.Code, null), placeholders,
                $"{dedupKey}:{lang}"), ct);
        }
    }
}

/// <summary>The detail page's timeline (also audited centrally).</summary>
internal static class Timeline
{
    public static void Add(ExcDbContext db, ExceptionRecord e, string type, Guid? actor, DateTimeOffset at, object? data = null) =>
        db.Events.Add(new ExceptionEvent
        {
            Id = Guid.CreateVersion7(), ExceptionId = e.Id, Type = type, ActorId = actor, At = at,
            Data = data is null ? "{}" : JsonSerializer.Serialize(data, JsonSerializerOptions.Web),
        });
}

/// <summary>Per-tenant settings with defaults (max 12 months, reminders [30], renewal allowed).</summary>
internal sealed class SettingsReader(ExcDbContext db)
{
    private ExcSettings? _cached;

    public async Task<ExcSettings> GetAsync(CancellationToken ct) =>
        _cached ??= await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new ExcSettings();

    public void Forget() => _cached = null;
}

/// <summary>EXC-nnnn per tenant: a counter row bumped inside the caller's transaction (a rollback gives the number back).</summary>
internal static class Codes
{
    public static async Task<string> NextAsync(ExcDbContext db, CancellationToken ct)
    {
        var n = await db.Database.SqlQueryRaw<int>("""
            INSERT INTO exc.code_counter (tenant_id, last_value) VALUES (kernel.current_tenant(), 1)
            ON CONFLICT (tenant_id) DO UPDATE SET last_value = exc.code_counter.last_value + 1
            RETURNING last_value AS "Value"
            """).ToListAsync(ct);
        return Format(n[0]);
    }

    public static string Format(int n) => $"EXC-{n:0000}";
}
