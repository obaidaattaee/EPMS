using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Events;
using Epms.Kernel.Flags;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Sample.Contracts;
using Epms.Modules.Sample.Domain;
using Epms.Modules.Sample.Infrastructure;
using FluentValidation;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Sample.Application;

public sealed class CreateItemValidator : AbstractValidator<CreateItemRequest>
{
    public CreateItemValidator()
    {
        RuleFor(x => x.Code).NotEmpty().MaximumLength(Item.CodeMax).Matches("^[A-Za-z0-9-]+$").Label("Code", "الرمز");
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Item.NameMax).Label("Name", "الاسم");
        RuleFor(x => x.Description).MaximumLength(Item.DescriptionMax).Label("Description", "الوصف");
    }
}

public sealed class UpdateItemValidator : AbstractValidator<UpdateItemRequest>
{
    public UpdateItemValidator()
    {
        RuleFor(x => x.Name).NotEmpty().MaximumLength(Item.NameMax).Label("Name", "الاسم");
        RuleFor(x => x.Description).MaximumLength(Item.DescriptionMax).Label("Description", "الوصف");
    }
}

internal sealed record ItemCursor(DateTimeOffset At, Guid Id);

/// <summary>One plain class per use case (no MediatR). Endpoints stay thin.</summary>
public sealed class ItemHandlers(
    SampleDbContext db, IUnitOfWork uow, IAuditWriter audit, IOutbox outbox, IPermissionService permissions,
    ICurrentUser user, IClock clock, IFeatureFlags flags)
{
    public async Task<Page<ItemDto>> ListAsync(string? cursor, int? limit, CancellationToken ct)
    {
        await flags.RequireAsync(KernelFlags.Sample, ct);
        permissions.Require(SamplePermissions.Use);
        var take = Cursor.Limit(limit);
        var c = Cursor.Decode<ItemCursor>(cursor);
        var q = db.Items.AsNoTracking();
        if (c is not null)
            q = q.Where(i => i.CreatedAt < c.At || (i.CreatedAt == c.At && i.Id.CompareTo(c.Id) < 0));
        var rows = await q.OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id).Take(take + 1).ToListAsync(ct);
        var next = rows.Count > take ? Cursor.Encode(new ItemCursor(rows[take - 1].CreatedAt, rows[take - 1].Id)) : null;
        return new Page<ItemDto>(rows.Take(take).Select(ToDto).ToList(), next);
    }

    public async Task<ItemDto> GetAsync(Guid id, CancellationToken ct)
    {
        await flags.RequireAsync(KernelFlags.Sample, ct);
        permissions.Require(SamplePermissions.Use);
        var item = await db.Items.AsNoTracking().FirstOrDefaultAsync(i => i.Id == id, ct) ?? throw new NotFoundException();
        return ToDto(item);
    }

    public async Task<ItemDto> CreateAsync(CreateItemRequest req, CancellationToken ct)
    {
        await flags.RequireAsync(KernelFlags.Sample, ct);
        permissions.Require(SamplePermissions.Use);
        await new CreateItemValidator().ValidateAndThrowAsync(req, ct);
        var code = Item.NormalizeCode(req.Code);

        return await uow.ExecuteAsync(async c =>
        {
            if (await db.Items.AnyAsync(i => i.Code == code, c))
                throw new ValidationFailedException(new Dictionary<string, string[]> { ["code"] = [Messages.CodeTaken(code)] });
            var item = Item.Create(code, req.Name, req.Description, req.FileId, user.UserId, clock.UtcNow);
            db.Items.Add(item);
            audit.Record("sample.item.created", "sample.item", item.Id.ToString(), after: new { item.Code, item.Name });
            outbox.Publish(new ItemCreated(item.Id, item.Code));
            return ToDto(item);
        }, ct);
    }

    public async Task<ItemDto> UpdateAsync(Guid id, UpdateItemRequest req, Func<long, bool> versionMatches, CancellationToken ct)
    {
        await flags.RequireAsync(KernelFlags.Sample, ct);
        permissions.Require(SamplePermissions.Use);
        await new UpdateItemValidator().ValidateAndThrowAsync(req, ct);
        return await uow.ExecuteAsync(async c =>
        {
            var item = await db.Items.FirstOrDefaultAsync(i => i.Id == id, c) ?? throw new NotFoundException();
            if (!versionMatches(item.Version)) throw new PreconditionFailedException();
            var before = new { item.Name, item.Description };
            if (item.Update(req.Name, req.Description, clock.UtcNow))
                audit.Record("sample.item.updated", "sample.item", item.Id.ToString(), before, new { item.Name, item.Description });
            return ToDto(item);
        }, ct);
    }

    internal static ItemDto ToDto(Item i) =>
        new(i.Id, i.Code, i.Name, i.Description, i.FileId, i.Version, i.CreatedBy, i.CreatedAt, i.UpdatedAt);
}

internal static class Messages
{
    public static string CodeTaken(string code) =>
        System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar"
            ? $"الرمز {code} مستخدم من قبل."
            : $"Code {code} is already used.";
}

/// <summary>Exactly-once effect demo: counts created items (inbox de-dup makes redelivery harmless).</summary>
public sealed class ItemCreatedStatsHandler(SampleDbContext db, Epms.Kernel.Tenancy.ITenantContext tenant) : IIntegrationEventHandler<ItemCreated>
{
    public async Task HandleAsync(ItemCreated evt, CancellationToken ct)
    {
        // Atomic upsert: concurrent handlers for different messages never collide.
        var tenantId = tenant.TenantId;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO sample.item_stats (tenant_id, created_count) VALUES ({tenantId}, 1)
            ON CONFLICT (tenant_id) DO UPDATE SET created_count = sample.item_stats.created_count + 1
            """, ct);
    }
}
