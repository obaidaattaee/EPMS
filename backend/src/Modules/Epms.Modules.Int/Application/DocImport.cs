using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Epms.Kernel.Api;
using Epms.Kernel.Audit;
using Epms.Kernel.Data;
using Epms.Kernel.Files;
using Epms.Kernel.Imports;
using Epms.Kernel.Security;
using Epms.Kernel.Time;
using Epms.Modules.Int.Domain;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Epms.Modules.Int.Application;

/// <summary>One file found in SharePoint or Drive, with the source metadata that is kept on the created document (LIB-11).</summary>
public sealed record SourceFile(string Name, string DownloadUrl, string? Author, DateTimeOffset? Modified, string Path, string WebUrl,
    IReadOnlyDictionary<string, string?> Columns, bool NeedsAuth);

public sealed record DocImportRequest(string? Path, string? FolderId, string? TypeCode, string? Category, string? Department, string? OwnerEmail,
    string? Classification, Dictionary<string, string>? ColumnMap);

/// <summary>The metadata sheet for M03's importer (pure): one row per file, the source metadata in `custom` (source_*), formula-safe.</summary>
public static class DocImportSheet
{
    public static readonly string[] Header = ["title_en", "type", "category", "department", "owner_email", "classification", "file_name", "custom"];

    public static string Csv(IReadOnlyList<SourceFile> files, DocImportRequest r)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', Header));
        foreach (var f in files)
        {
            var title = r.ColumnMap?.GetValueOrDefault("title_en") is { } col && f.Columns.TryGetValue(col, out var t) && !string.IsNullOrWhiteSpace(t)
                ? t! : Path.GetFileNameWithoutExtension(f.Name);
            var custom = string.Join("; ", new[]
            {
                ("source_url", f.WebUrl), ("source_author", f.Author), ("source_modified", f.Modified?.ToString("yyyy-MM-dd")), ("source_path", f.Path),
            }.Where(x => !string.IsNullOrWhiteSpace(x.Item2)).Select(x => $"{x.Item1}={x.Item2!.Replace(";", ",").Replace("=", "-")}"));
            sb.AppendLine(string.Join(',', new[] { title, r.TypeCode, r.Category, r.Department, r.OwnerEmail, r.Classification ?? "internal", f.Name, custom }
                .Select(CellSafety.Csv)));
        }
        return sb.ToString();
    }
}

/// <summary>
/// SharePoint (Graph) and Google Drive import (INT-05, LIB-11): lists a folder through the outbound guard, downloads the files, and hands M03 a
/// ZIP plus a metadata sheet as a kernel import job (importer lib.documents) stopped at the dry run, so the admin reviews it in the Import center.
/// </summary>
internal sealed class DocImportService(IntAccess access, IConnectorSettingsReader connectors, IOutboundHttp outbound, IFileService files, IImportPipeline pipeline,
    IAuditWriter audit, IUnitOfWork uow, IClock clock, ICurrentUser me)
{
    private const int MaxFiles = 200;
    private const long MaxBytes = 50L * 1024 * 1024;

    public async Task<ImportJobDto> StartAsync(string kind, DocImportRequest r, CancellationToken ct)
    {
        access.RequireManage();
        var errors = new Dictionary<string, string[]>();
        foreach (var (k, v) in new[] { ("typeCode", r.TypeCode), ("category", r.Category), ("department", r.Department), ("ownerEmail", r.OwnerEmail) })
            if (string.IsNullOrWhiteSpace(v)) errors[k] = ["required"];
        if (errors.Count > 0) throw new ValidationFailedException(errors);
        var s = await connectors.GetAsync(kind, ct) ?? throw new NotFoundException("connector_not_connected");
        var (list, token) = kind switch
        {
            ConnectorKinds.SharePoint => await SharePointAsync(s, r.Path ?? "", ct),
            ConnectorKinds.GDrive => await DriveAsync(s, r.FolderId ?? s.Str("folderId") ?? "", ct),
            _ => throw new NotFoundException("connector_kind_unknown"),
        };
        if (list.Count == 0) throw new EpmsProblemException(422, "import_source_empty");
        using var zipStream = new MemoryStream();
        using (var zip = new ZipArchive(zipStream, ZipArchiveMode.Create, true))
        {
            using var http = await outbound.ClientAsync(ct, TimeSpan.FromMinutes(2));
            foreach (var f in list.Take(MaxFiles))
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, f.DownloadUrl);
                if (f.NeedsAuth) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                using var res = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
                if (!res.IsSuccessStatusCode || res.Content.Headers.ContentLength > MaxBytes) continue;
                var entry = zip.CreateEntry(f.Name, CompressionLevel.Fastest);
                await using var es = entry.Open();
                await (await res.Content.ReadAsStreamAsync(ct)).CopyToAsync(es, ct);
            }
        }
        var zipId = await files.StoreGeneratedAsync("kernel", null, $"{kind}-import.zip", "application/zip", zipStream.ToArray(), ct);
        var sheetId = await files.StoreGeneratedAsync("kernel", null, $"{kind}-import.csv", "text/csv", Encoding.UTF8.GetBytes(DocImportSheet.Csv(list.Take(MaxFiles).ToList(), r)), ct);
        var job = await pipeline.UploadAsync("lib.documents", sheetId, me.PreferredLanguage == "ar" ? "ar" : "en", ct);
        await pipeline.SetOptionsAsync(job.Id, JsonSerializer.SerializeToElement(new { zipFileId = zipId }), ct);
        var dry = await pipeline.DryRunAsync(job.Id, ct);
        await uow.ExecuteAsync(_ =>
        {
            audit.Record("int.import.started", "kernel.import", job.Id.ToString(), after: new { kind, files = Math.Min(list.Count, MaxFiles) });
            return Task.CompletedTask;
        }, ct);
        return dry;
    }

    private async Task<(IReadOnlyList<SourceFile>, string)> SharePointAsync(ConnectorSettings s, string path, CancellationToken ct)
    {
        using var http = await outbound.ClientAsync(ct);
        var tokenRes = await http.PostAsync($"https://login.microsoftonline.com/{Uri.EscapeDataString(s.Str("azureTenantId") ?? "")}/oauth2/v2.0/token",
            new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "client_credentials", ["client_id"] = s.Str("clientId") ?? "", ["client_secret"] = s.Secret("clientSecret") ?? "",
                ["scope"] = "https://graph.microsoft.com/.default",
            }), ct);
        if (!tokenRes.IsSuccessStatusCode) throw new EpmsProblemException(502, "import_source_auth_failed");
        var token = JsonNode.Parse(await tokenRes.Content.ReadAsStringAsync(ct))!["access_token"]!.GetValue<string>();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var site = new Uri(s.Str("siteUrl")!);
        var siteJson = JsonNode.Parse(await http.GetStringAsync($"https://graph.microsoft.com/v1.0/sites/{site.Host}:{site.AbsolutePath.TrimEnd('/')}", ct))!;
        var siteId = siteJson["id"]!.GetValue<string>();
        var folder = string.IsNullOrWhiteSpace(path) ? "root" : $"root:/{Uri.EscapeDataString(path.Trim('/')).Replace("%2F", "/")}:";
        var url = $"https://graph.microsoft.com/v1.0/sites/{siteId}/drive/{folder}/children?$expand=listItem($expand=fields)&$top=200";
        var result = new List<SourceFile>();
        while (url is not null && result.Count < MaxFiles)
        {
            var page = JsonNode.Parse(await http.GetStringAsync(url, ct))!;
            foreach (var item in (page["value"] as JsonArray ?? []).OfType<JsonObject>().Where(i => i["file"] is not null))
            {
                var fields = item["listItem"]?["fields"] as JsonObject ?? [];
                result.Add(new SourceFile(JsonCfg.Str(item, "name")!, JsonCfg.Str(item, "@microsoft.graph.downloadUrl") ?? "",
                    item["createdBy"]?["user"]?["displayName"]?.GetValue<string>(),
                    DateTimeOffset.TryParse(JsonCfg.Str(item, "lastModifiedDateTime"), out var m) ? m : null,
                    item["parentReference"]?["path"]?.GetValue<string>() ?? path, JsonCfg.Str(item, "webUrl") ?? "", JsonCfg.Flat(fields), false));
            }
            url = page["@odata.nextLink"]?.GetValue<string>();
        }
        return (result.Where(f => f.DownloadUrl.Length > 0).ToList(), token);
    }

    private async Task<(IReadOnlyList<SourceFile>, string)> DriveAsync(ConnectorSettings s, string folderId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(folderId)) throw new ValidationFailedException(new Dictionary<string, string[]> { ["folderId"] = ["required"] });
        using var http = await outbound.ClientAsync(ct);
        var token = await GoogleTokenAsync(http, s, "https://www.googleapis.com/auth/drive.readonly", s.Str("delegatedUser"), clock.UtcNow, ct);
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        var q = Uri.EscapeDataString($"'{folderId.Replace("'", "")}' in parents and trashed = false");
        var url = $"https://www.googleapis.com/drive/v3/files?q={q}&pageSize=200&fields=nextPageToken,files(id,name,mimeType,modifiedTime,owners(displayName),webViewLink,properties)";
        var page = JsonNode.Parse(await http.GetStringAsync(url, ct))!;
        var result = new List<SourceFile>();
        foreach (var f in (page["files"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (JsonCfg.Str(f, "mimeType")?.StartsWith("application/vnd.google-apps", StringComparison.Ordinal) == true) continue; // native Docs need export
            result.Add(new SourceFile(JsonCfg.Str(f, "name")!, $"https://www.googleapis.com/drive/v3/files/{JsonCfg.Str(f, "id")}?alt=media",
                f["owners"]?[0]?["displayName"]?.GetValue<string>(), DateTimeOffset.TryParse(JsonCfg.Str(f, "modifiedTime"), out var m) ? m : null,
                folderId, JsonCfg.Str(f, "webViewLink") ?? "", JsonCfg.Flat(f["properties"] as JsonObject ?? []), true));
        }
        return (result, token);
    }

    /// <summary>Google service-account token (JWT bearer grant, RS256 with the account's key; optional domain-wide delegation subject).</summary>
    internal static async Task<string> GoogleTokenAsync(HttpClient http, ConnectorSettings s, string scope, string? subject, DateTimeOffset now, CancellationToken ct)
    {
        var key = JsonNode.Parse(s.Secret("serviceAccountKey") ?? "{}") as JsonObject ?? [];
        var rsa = RSA.Create();
        rsa.ImportFromPem(JsonCfg.Str(key, "private_key") ?? throw new EpmsProblemException(422, "service_account_key_invalid"));
        var claims = new Dictionary<string, object>
        {
            ["iss"] = JsonCfg.Str(key, "client_email") ?? s.Str("serviceAccountEmail") ?? "", ["scope"] = scope, ["aud"] = "https://oauth2.googleapis.com/token",
        };
        if (!string.IsNullOrWhiteSpace(subject)) claims["sub"] = subject;
        var assertion = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims, IssuedAt = now.UtcDateTime, Expires = now.UtcDateTime.AddMinutes(30),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256),
        });
        var res = await http.PostAsync("https://oauth2.googleapis.com/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer", ["assertion"] = assertion,
        }), ct);
        if (!res.IsSuccessStatusCode) throw new EpmsProblemException(502, "import_source_auth_failed");
        return JsonNode.Parse(await res.Content.ReadAsStringAsync(ct))!["access_token"]!.GetValue<string>();
    }
}
