using Epms.Kernel.Api;
using Epms.Kernel.Time;
using Epms.Modules.Ten.Domain;
using Epms.Modules.Ten.Infrastructure;
using Npgsql;

namespace Epms.Modules.Ten.Application;

public sealed record PlanDto(Guid Id, string Code, int Version, string NameEn, string NameAr, string DescriptionEn, string DescriptionAr, int? UserLimit,
    int? StorageGb, long? AiTokensMonth, int? MaxFrameworks, bool IsActive, long Tenants, IReadOnlyDictionary<string, bool> Features);

public sealed record PlanInput(string? Code, string? NameEn, string? NameAr, string? DescriptionEn, string? DescriptionAr, int? UserLimit, int? StorageGb,
    long? AiTokensMonth, int? MaxFrameworks, Dictionary<string, bool>? Features);

/// <summary>Plan catalogue (TEN-04). Editing saves a new version; tenants keep their version until moved.</summary>
public sealed class PlanService(PlatformDb db, OperatorContext ctx, OperatorAudit audit, IClock clock)
{
    public async Task<IReadOnlyList<PlanDto>> ListAsync(bool includeInactive, CancellationToken ct)
    {
        await using var conn = await db.OpenAsync(ct);
        return await ListAsync(conn, null, includeInactive, null, ct);
    }

    internal static async Task<IReadOnlyList<PlanDto>> ListAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, bool includeInactive, Guid? only, CancellationToken ct)
    {
        var features = (await Sql.ListAsync(conn, tx, "SELECT plan_id, feature_key, enabled FROM ten.plan_feature", r => (r.GetGuid(0), r.GetString(1), r.GetBoolean(2)), ct))
            .GroupBy(x => x.Item1).ToDictionary(g => g.Key, g => (IReadOnlyDictionary<string, bool>)g.ToDictionary(x => x.Item2, x => x.Item3));
        return await Sql.ListAsync(conn, tx, """
            SELECT p.id, p.code, p.version, p.name_en, p.name_ar, p.description_en, p.description_ar, p.user_limit, p.storage_gb, p.ai_tokens_month,
                   p.max_frameworks, p.is_active,
                   (SELECT count(*) FROM ten.tenant_profile pr JOIN ten.plan p2 ON p2.id = pr.plan_id JOIN kernel.tenant t ON t.id = pr.tenant_id
                    WHERE p2.code = p.code AND t.status <> 'purged')
            FROM ten.plan p WHERE ($1 OR p.is_active) AND ($2::uuid IS NULL OR p.id = $2)
            ORDER BY coalesce(p.user_limit, 2147483647), p.code, p.version DESC
            """, r => new PlanDto(r.GetGuid(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6), r.I(7), r.I(8),
                r.L(9), r.I(10), r.GetBoolean(11), r.GetInt64(12),
                FeatureKeys.All.ToDictionary(k => k, k => features.TryGetValue(r.GetGuid(0), out var f) && f.GetValueOrDefault(k))), ct,
            includeInactive, only is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Uuid) : only.Value);
    }

    private static void Validate(PlanInput p, bool create)
    {
        var errors = new Dictionary<string, string[]>();
        if (create && (p.Code is null || !System.Text.RegularExpressions.Regex.IsMatch(p.Code, "^[a-z][a-z0-9_-]{1,30}$"))) errors["code"] = ["a-z, 0-9, - or _ (2-31)"];
        Validation.Text(errors, "nameEn", p.NameEn, 2, 60);
        Validation.Text(errors, "nameAr", p.NameAr, 2, 60);
        if (p.DescriptionEn is { Length: > 200 }) errors["descriptionEn"] = ["max 200"];
        if (p.DescriptionAr is { Length: > 200 }) errors["descriptionAr"] = ["max 200"];
        if (p.UserLimit is <= 0) errors["userLimit"] = ["positive or empty"];
        if (p.StorageGb is <= 0) errors["storageGb"] = ["positive or empty"];
        if (p.AiTokensMonth is < 0) errors["aiTokensMonth"] = ["zero or more"];
        if (p.MaxFrameworks is < 0) errors["maxFrameworks"] = ["zero or more"];
        if (p.Features?.Keys.Any(k => !FeatureKeys.Known(k)) == true) errors["features"] = ["unknown feature key"];
        Validation.Require(errors);
    }

    public async Task<PlanDto> CreateAsync(PlanInput p, CancellationToken ct)
    {
        Validate(p, true);
        var op = ctx.Required;
        return await db.InTransactionAsync(async (conn, tx) =>
        {
            if (await Sql.ScalarLongAsync(conn, tx, "SELECT count(*) FROM ten.plan WHERE code = $1", ct, p.Code) > 0) throw new EpmsProblemException(409, "plan_code_taken");
            var id = await InsertAsync(conn, tx, p, p.Code!, 1, op.ActorId, ct);
            await audit.PlatformAsync(op, "plan.created", "plan", id.ToString(), null, null, p, ct, conn, tx);
            return (await ListAsync(conn, tx, true, id, ct))[0];
        }, ct);
    }

    public async Task<PlanDto> UpdateAsync(Guid id, PlanInput p, CancellationToken ct)
    {
        Validate(p, false);
        var op = ctx.Required;
        return await db.InTransactionAsync(async (conn, tx) =>
        {
            var cur = (await Sql.ListAsync(conn, tx, "SELECT code, version, is_active FROM ten.plan WHERE id = $1 FOR UPDATE", r => (r.GetString(0), r.GetInt32(1), r.GetBoolean(2)), ct, id))
                .FirstOrDefault();
            if (cur.Item1 is null) throw new NotFoundException();
            if (!cur.Item3) throw new EpmsProblemException(409, "plan_superseded");
            var next = (int)await Sql.ScalarLongAsync(conn, tx, "SELECT max(version) + 1 FROM ten.plan WHERE code = $1", ct, cur.Item1);
            await Sql.ExecAsync(conn, tx, "UPDATE ten.plan SET is_active = false WHERE code = $1", ct, cur.Item1);
            var nid = await InsertAsync(conn, tx, p, cur.Item1, next, op.ActorId, ct);
            await audit.PlatformAsync(op, "plan.versioned", "plan", nid.ToString(), null, new { id, version = cur.Item2 }, new { version = next, p }, ct, conn, tx);
            return (await ListAsync(conn, tx, true, nid, ct))[0];
        }, ct);
    }

    private async Task<Guid> InsertAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PlanInput p, string code, int version, string by, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        await Sql.ExecAsync(conn, tx, """
            INSERT INTO ten.plan (id, code, version, name_en, name_ar, description_en, description_ar, user_limit, storage_gb, ai_tokens_month, max_frameworks,
                is_active, created_by, created_at)
            VALUES ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, true, $12, $13)
            """, ct, id, code, version, p.NameEn!.Trim(), p.NameAr!.Trim(), p.DescriptionEn?.Trim() ?? "", p.DescriptionAr?.Trim() ?? "",
            p.UserLimit is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Integer) : p.UserLimit.Value,
            p.StorageGb is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Integer) : p.StorageGb.Value,
            p.AiTokensMonth is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Bigint) : p.AiTokensMonth.Value,
            p.MaxFrameworks is null ? Sql.Null(NpgsqlTypes.NpgsqlDbType.Integer) : p.MaxFrameworks.Value, by, clock.UtcNow);
        foreach (var k in FeatureKeys.All)
            await Sql.ExecAsync(conn, tx, "INSERT INTO ten.plan_feature (plan_id, feature_key, enabled) VALUES ($1, $2, $3)", ct, id, k, p.Features?.GetValueOrDefault(k) ?? false);
        return id;
    }
}
