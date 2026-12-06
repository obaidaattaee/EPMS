using Epms.Kernel.Audit;
using Epms.Kernel.Files;
using Epms.Kernel.Flags;
using Epms.Kernel.Imports;
using Epms.Kernel.Security;
using Epms.Kernel.Tenancy;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Epms.Kernel.Api;

public sealed record BeginUploadBody(string OwnerModule, string? OwnerRef, string Name, string? ContentType, long Size);
public sealed record StartImportBody(string ImporterKey, Guid FileId);
public sealed record DevIdentityDto(string Id, string NameEn, string NameAr, string[] Roles);

internal static class KernelEndpoints
{
    public static void Map(IEndpointRouteBuilder app, bool devAuth)
    {
        var api = app.MapGroup("/api/v1").WithTags("kernel");

        // GET /api/v1/me is owned by the identity module (M01).

        if (devAuth)
            api.MapGet("/dev/identities", (RoleTemplates templates) =>
                    templates.DevIdentities.Select(d => new DevIdentityDto(d.Id, d.NameEn, d.NameAr, d.Roles)))
                .WithName("ListDevIdentities");

        var k = api.MapGroup("/kernel");

        k.MapGet("/flags", async (IFeatureFlags flags, CancellationToken ct) => Results.Ok(await flags.AllAsync(ct)))
            .RequireUser().WithName("GetFlags");

        // Files
        k.MapPost("/files", async (BeginUploadBody body, IFileService files, CancellationToken ct) =>
                Results.Ok(await files.BeginUploadAsync(new BeginUploadRequest(body.OwnerModule, body.OwnerRef, body.Name,
                    body.ContentType ?? "application/octet-stream", body.Size), ct)))
            .RequireUser().WithName("BeginUpload");

        // Signed upload target (the "uploadUrl"). Authorised by the signature; the tenant still comes from the host.
        k.MapPut("/files/{id:guid}/content", async (Guid id, long exp, string? sig, HttpRequest req, UrlSigner signer,
                ITenantContext tenant, IFileService files, CancellationToken ct) =>
            {
                if (signer.Validate("upload", tenant.TenantId, id, exp, sig) is { } err) throw new EpmsProblemException(403, err);
                await files.ReceiveAsync(id, req.Body, ct);
                return Results.NoContent();
            }).WithName("UploadContent").DisableAntiforgery();

        k.MapPost("/files/{id:guid}/complete", async (Guid id, IFileService files, CancellationToken ct) =>
            {
                await files.CompleteAsync(id, ct);
                return Results.Accepted($"/api/v1/kernel/files/{id}");
            }).RequireUser().WithName("CompleteUpload");

        // Upload status for the uploader only: a file id alone must never yield a download link (modules serve files behind their own checks).
        k.MapGet("/files/{id:guid}", async (Guid id, IFileService files, CancellationToken ct) =>
                await files.GetOwnUploadAsync(id, ct) is { } f ? Results.Ok(f) : throw new NotFoundException())
            .RequireUser().WithName("GetFile");

        // Signed download (expires after Files:DownloadUrlMinutes → 403 link_expired).
        k.MapGet("/files/{id:guid}/content", async (Guid id, long exp, string? sig, UrlSigner signer, ITenantContext tenant,
                IFileService files, CancellationToken ct) =>
            {
                if (signer.Validate("download", tenant.TenantId, id, exp, sig) is { } err) throw new EpmsProblemException(403, err);
                var (stream, name, type) = await files.OpenReadAsync(id, ct);
                return Results.File(stream, type, name);
            }).WithName("DownloadContent");

        // Imports
        k.MapGet("/importers", (IImportPipeline p) => Results.Ok(p.ListImporters())).RequireUser().WithName("ListImporters");

        k.MapGet("/importers/{key}/template", (string key, string? format, IImportPipeline p) =>
            {
                var (content, name, type) = p.DownloadTemplate(key, format == "csv" ? "csv" : "xlsx");
                return Results.File(content, type, name);
            }).RequireUser().WithName("DownloadImportTemplate");

        var imports = k.MapGroup("/imports").RequireUser();
        imports.MapPost("", async (StartImportBody body, HttpContext http, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.UploadAsync(body.ImporterKey, body.FileId, RequestLanguage.Of(http), ct))).WithName("StartImport");
        imports.MapPut("/{id:guid}/mapping", async (Guid id, Dictionary<string, string?> mapping, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.SetMappingAsync(id, mapping, ct))).WithName("SetImportMapping");
        imports.MapPut("/{id:guid}/options", async (Guid id, System.Text.Json.JsonElement options, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.SetOptionsAsync(id, options, ct))).WithName("SetImportOptions");
        imports.MapPost("/{id:guid}/dry-run", async (Guid id, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.DryRunAsync(id, ct))).WithName("DryRunImport");
        imports.MapPost("/{id:guid}/commit", async (Guid id, IImportPipeline p, CancellationToken ct) =>
            Results.Accepted($"/api/v1/kernel/imports/{id}", await p.CommitAsync(id, ct))).WithName("CommitImport");
        imports.MapPost("/{id:guid}/cancel", async (Guid id, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.CancelAsync(id, ct))).WithName("CancelImport");
        imports.MapGet("/{id:guid}", async (Guid id, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.GetAsync(id, ct))).WithName("GetImport");
        imports.MapGet("/{id:guid}/errors", async (Guid id, HttpContext http, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.ErrorsAsync(id, RequestLanguage.Of(http), ct))).WithName("ListImportErrors");
        imports.MapGet("/{id:guid}/errors.xlsx", async (Guid id, IImportPipeline p, CancellationToken ct) =>
            {
                var (content, name) = await p.ErrorFileAsync(id, ct);
                return Results.File(content, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", name);
            }).WithName("DownloadImportErrors");
        imports.MapGet("", async (string? importer, IImportPipeline p, CancellationToken ct) =>
            Results.Ok(await p.HistoryAsync(importer, ct))).WithName("ImportHistory");

        // Audit chain verification (AUD-02)
        k.MapGet("/audit/verify", async ([FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to,
                IAuditChainVerifier verifier, CancellationToken ct) => Results.Ok(await verifier.VerifyAsync(from, to, ct)))
            .RequirePermission(KernelPermissions.AuditVerify).WithName("VerifyAuditChain");
    }
}
