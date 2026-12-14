using System.Text;
using Epms.Kernel.Api;
using Epms.Kernel.Data;
using Epms.Kernel.Files;
using Epms.Kernel.Notifications;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Epms.Modules.Iam.Contracts;
using Epms.Modules.Vio.Contracts;
using Epms.Modules.Vio.Domain;
using Epms.Modules.Vio.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Epms.Modules.Vio.Application;

/// <summary>
/// Opens the unit of work every <c>vio</c> query runs in, with the transaction-local settings the case-team RLS policy reads (SDC-05):
/// a user (their memberships become <c>app.vio_cases</c>), the case bound by a verified key, or system work (intake, key checks, statistics, seed).
/// The settings vanish at commit, so a pooled connection never carries them into another request.
/// </summary>
internal sealed class VioScope(DbSession session, IUnitOfWork uow)
{
    public Task<T> AsUserAsync<T>(Guid userId, Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
        uow.ExecuteAsync(async c => { await ApplyUserAsync(userId, c); return await work(c); }, ct);

    public Task<T> AsCaseAsync<T>(Guid caseId, Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
        uow.ExecuteAsync(async c => { await SetAsync(c, ("app.vio_mode", ""), ("app.vio_user", ""), ("app.vio_cases", ""), ("app.vio_case", caseId.ToString())); return await work(c); }, ct);

    public Task<T> AsSystemAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct) =>
        uow.ExecuteAsync(async c => { await SetAsync(c, ("app.vio_mode", "system"), ("app.vio_user", ""), ("app.vio_cases", ""), ("app.vio_case", "")); return await work(c); }, ct);

    /// <summary>Re-reads the caller's memberships (after adding someone in the same transaction, for example).</summary>
    public async Task ApplyUserAsync(Guid userId, CancellationToken ct)
    {
        await SetAsync(ct, ("app.vio_mode", ""), ("app.vio_case", ""), ("app.vio_cases", ""), ("app.vio_user", userId.ToString()));
        var ids = new List<string>();
        await using (var cmd = new NpgsqlCommand("SELECT case_id FROM vio.case_member WHERE user_id = $1", session.Connection, session.Transaction))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = userId });
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) ids.Add(r.GetGuid(0).ToString());
        }
        await SetAsync(ct, ("app.vio_cases", string.Join(',', ids)));
    }

    private async Task SetAsync(CancellationToken ct, params (string Key, string Value)[] values)
    {
        var sql = new StringBuilder("SELECT ");
        await using var cmd = new NpgsqlCommand { Connection = session.Connection, Transaction = session.Transaction };
        for (var i = 0; i < values.Length; i++)
        {
            if (i > 0) sql.Append(", ");
            sql.Append($"set_config(${i * 2 + 1}, ${i * 2 + 2}, true)");
            cmd.Parameters.Add(new NpgsqlParameter { Value = values[i].Key });
            cmd.Parameters.Add(new NpgsqlParameter { Value = values[i].Value });
        }
        cmd.CommandText = sql.ToString();
        await cmd.ExecuteNonQueryAsync(ct);
    }
}

/// <summary>Case text at rest: AES-GCM with the tenant DEK; the key id is stored in front so rotation never strands old text.</summary>
internal sealed class CaseCipher(ITenantKeyring keyring)
{
    public async Task<byte[]> EncryptAsync(string text, CancellationToken ct)
    {
        var (id, key) = await keyring.CurrentAsync(ct);
        return [.. id.ToByteArray(), .. Crypto.Encrypt(key, Encoding.UTF8.GetBytes(text))];
    }

    public async Task<string> DecryptAsync(byte[] blob, CancellationToken ct)
    {
        var key = await keyring.GetAsync(new Guid(blob.AsSpan(0, 16)), ct);
        return Encoding.UTF8.GetString(Crypto.Decrypt(key, blob[16..]));
    }

    public async Task<string?> DecryptOrNullAsync(byte[]? blob, CancellationToken ct) => blob is null ? null : await DecryptAsync(blob, ct);

    /// <summary>The key-lookup secret for new keys, and every secret that may have been used for stored keys.</summary>
    public Task<(Guid KeyId, byte[] Key)> CurrentKeyAsync(CancellationToken ct) => keyring.CurrentAsync(ct);
    public Task<byte[]> KeyAsync(Guid id, CancellationToken ct) => keyring.GetAsync(id, ct);
}

/// <summary>Who may do what (SDC-23: permissions and case-team membership, never role names).</summary>
internal sealed class VioAccess(ICurrentUser me, IPermissionService permissions, IHttpContextAccessor http)
{
    public Guid Me => Guid.TryParse(me.UserId, out var id) ? id : throw new EpmsProblemException(401, "unauthenticated");
    /// <summary>The language of the screen asking (Accept-Language), so names match the UI it is shown in.</summary>
    public string Language => RequestLanguage.Of(http.HttpContext);
    public bool CanReport => permissions.Has(VioPermissions.Report);
    public bool CanManage => permissions.Has(VioPermissions.ManageCases);
    public bool CanAssign => permissions.Has(VioPermissions.AssignCases);
    /// <summary>Speak-up settings: vio.configure, or the tenant administrator's config.org (the mockup gives both the settings screen). Never case content.</summary>
    public bool CanConfigure => permissions.Has(VioPermissions.Configure) || permissions.Has(VioPermissions.ConfigOrg);
    public void RequireReport() => permissions.Require(VioPermissions.Report);
    public void RequireManage() => permissions.Require(VioPermissions.ManageCases);
    public void RequireConfigure() { if (!CanConfigure) permissions.Require(VioPermissions.Configure); }
}

/// <summary>Per-tenant settings with defaults (anonymity on, external users allowed, no intake team).</summary>
internal sealed class SettingsReader(VioDbContext db)
{
    public async Task<VioSettings> GetAsync(CancellationToken ct) => await db.Settings.AsNoTracking().FirstOrDefaultAsync(ct) ?? new VioSettings();
}

/// <summary>Content-free notifications (SDC-13): a case reference only, in the recipient's language.</summary>
internal sealed class VioNotifier(INotifier notifier)
{
    public Task CaseAsync(string eventKey, IEnumerable<Guid> recipients, Case c, string dedup, CancellationToken ct, IDictionary<string, string>? extra = null)
    {
        var ids = recipients.Distinct().ToList();
        if (ids.Count == 0) return Task.CompletedTask;
        var placeholders = new Dictionary<string, string> { ["case.ref"] = c.Ref, ["case.hint"] = $"…{c.KeyHint}" };
        if (extra is not null) foreach (var (k, v) in extra) placeholders[k] = v;
        return notifier.RaiseAsync(new NotificationRequest(eventKey, ids, new NotificationObject("violation_case", c.Ref), placeholders, dedup), ct);
    }

    /// <summary>To the named reporter only: their own key and a link to My Requests (never the case workspace).</summary>
    public Task ReporterAsync(Case c, string dedup, CancellationToken ct) =>
        c.ReporterId is { } r && c.KeyClear is { } key
            ? notifier.RaiseAsync(new NotificationRequest("violation.status_changed", [r], new NotificationObject("violation_report", c.Ref),
                new Dictionary<string, string> { ["case.key"] = key }, dedup), ct)
            : Task.CompletedTask;
}

/// <summary>CASE-nnnn per tenant: a counter bumped inside the caller's transaction (system scope).</summary>
internal static class Codes
{
    public static async Task<string> NextAsync(VioDbContext db, CancellationToken ct)
    {
        var n = await db.Database.SqlQueryRaw<int>("""
            INSERT INTO vio.code_counter (tenant_id, last_value) VALUES (kernel.current_tenant(), 1)
            ON CONFLICT (tenant_id) DO UPDATE SET last_value = vio.code_counter.last_value + 1
            RETURNING last_value AS "Value"
            """).ToListAsync(ct);
        return $"CASE-{n[0]:0000}";
    }
}

internal static class Errors
{
    public static void Register()
    {
        void E(string code, string en, string ar) => ErrorCatalog.Register(code, en, ar);
        E("case_not_found", "We couldn't find that case.", "تعذّر العثور على هذه القضية.");
        E("anonymous_reporting_disabled", "Your organisation doesn't accept anonymous reports.", "لا تقبل منشأتك البلاغات دون هوية.");
        E("external_reporting_disabled", "Your organisation doesn't accept reports from external users.", "لا تقبل منشأتك البلاغات من المستخدمين الخارجيين.");
        E("identity_not_accepted", "This page is anonymous. Send no sign-in or API credentials with it.", "هذه الصفحة مجهولة الهوية. لا ترسل معها بيانات دخول أو مفاتيح.");
        E("case_key_invalid", "Case not found or key incorrect.", "القضية غير موجودة أو المفتاح غير صحيح.");
        E("case_key_attempts", "Too many attempts. Try again later.", "محاولات كثيرة. حاول لاحقًا.");
        E("speakup_session_expired", "Your session ended. Enter your case key again.", "انتهت جلستك. أدخل مفتاح القضية مرة أخرى.");
        E("case_transition_not_allowed", "This case can't move to that status.", "لا يمكن نقل القضية إلى هذه الحالة.");
        E("finding_required", "Add a finding before closing the case.", "أضف نتيجة التحقيق قبل إغلاق القضية.");
        E("reason_required", "Add a reason for this change.", "أضف سببًا لهذا التغيير.");
        E("case_action_not_allowed", "Only the case investigator or a lead can do this.", "لا يقوم بذلك إلا محقق القضية أو قائد فريق التحقيق.");
        E("evidence_not_ready", "An attachment is still being checked. Try again in a moment.", "ما زال أحد المرفقات قيد الفحص. حاول بعد لحظات.");
        E("evidence_rejected", "An attachment was rejected by the security scan. Remove it and try again.", "رُفض أحد المرفقات في الفحص الأمني. احذفه وحاول مرة أخرى.");
        E("itsm_not_configured", "No ticketing system is connected.", "لا يوجد نظام تذاكر مرتبط.");
        E("investigator_required", "Assign an investigator first.", "أسند القضية إلى محقق أولًا.");
        E("member_not_investigator", "This person can't handle cases.", "لا يملك هذا الشخص صلاحية التعامل مع القضايا.");
    }
}
