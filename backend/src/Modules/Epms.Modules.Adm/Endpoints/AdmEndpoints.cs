using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Adm.Application;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Epms.Modules.Adm.Endpoints;

/// <summary>M02 §6. Thin endpoints: bind → handler (which checks permission keys) → result. Writes need If-Match (428 / 412).</summary>
internal static class AdmEndpoints
{
    private static IfMatch Match(HttpContext http) => new(http.Request.Headers.IfMatch);

    private static IResult Versioned<T>(HttpContext http, T body, long version)
    {
        ETags.Set(http, version);
        return Results.Ok(body);
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        // Public: the sign-in page reads the tenant's colours, fonts and logo before anyone signs in.
        app.MapGroup("/api/v1/adm").WithTags("adm").MapGet("/branding/public", async (BrandingHandlers h, CancellationToken ct) =>
            Results.Ok(await h.GetPublicAsync(ct))).WithName("GetPublicBranding");

        var adm = app.MapGroup("/api/v1/adm").WithTags("adm").RequireUser();
        MapOrg(adm);
        MapDocSetup(adm);
        MapTimeRules(adm);
        MapBrandingAndHistory(adm);
    }

    private static void MapOrg(RouteGroupBuilder adm)
    {
        adm.MapGet("/org/stats", async (OrgHandlers h, CancellationToken ct) => Results.Ok(await h.StatsAsync(ct))).WithName("GetOrgStats");
        adm.MapGet("/org-units", async (bool? includeInactive, OrgHandlers h, CancellationToken ct) =>
            Results.Ok(await h.UnitsAsync(includeInactive ?? false, ct))).WithName("ListOrgUnits").RequireApiScope("directory.read");
        adm.MapGet("/org-units/{id:guid}", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var d = await h.UnitAsync(id, ct);
            return Versioned(http, d, d.Unit.Version);
        }).WithName("GetOrgUnit");
        adm.MapPost("/org-units", async (SaveOrgUnitRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var u = await h.CreateUnitAsync(body, ct);
            ETags.Set(http, u.Version);
            return Results.Created($"/api/v1/adm/org-units/{u.Id}", u);
        }).WithName("CreateOrgUnit");
        adm.MapPut("/org-units/{id:guid}", async (Guid id, SaveOrgUnitRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var u = await h.UpdateUnitAsync(id, body, Match(http), ct);
            return Versioned(http, u, u.Version);
        }).WithName("UpdateOrgUnit");
        adm.MapPost("/org-units/{id:guid}/activate", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var u = await h.SetUnitActiveAsync(id, true, Match(http), ct);
            return Versioned(http, u, u.Version);
        }).WithName("ActivateOrgUnit");
        adm.MapPost("/org-units/{id:guid}/deactivate", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var u = await h.SetUnitActiveAsync(id, false, Match(http), ct);
            return Versioned(http, u, u.Version);
        }).WithName("DeactivateOrgUnit");
        adm.MapDelete("/org-units/{id:guid}", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            await h.DeleteUnitAsync(id, Match(http), ct);
            return Results.NoContent();
        }).WithName("DeleteOrgUnit");

        adm.MapGet("/locations", async (OrgHandlers h, CancellationToken ct) => Results.Ok(await h.LocationsAsync(ct))).WithName("ListLocations");
        adm.MapPost("/locations", async (SaveLocationRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var l = await h.SaveLocationAsync(null, body, IfMatch.Any, ct);
            ETags.Set(http, l.Version);
            return Results.Created($"/api/v1/adm/locations/{l.Id}", l);
        }).WithName("CreateLocation");
        adm.MapPut("/locations/{id:guid}", async (Guid id, SaveLocationRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var l = await h.SaveLocationAsync(id, body, Match(http), ct);
            return Versioned(http, l, l.Version);
        }).WithName("UpdateLocation");
        adm.MapDelete("/locations/{id:guid}", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            await h.DeleteLocationAsync(id, Match(http), ct);
            return Results.NoContent();
        }).WithName("DeleteLocation");

        adm.MapGet("/job-titles", async (OrgHandlers h, CancellationToken ct) => Results.Ok(await h.JobTitlesAsync(ct))).WithName("ListJobTitles");
        adm.MapPost("/job-titles", async (SaveJobTitleRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var t = await h.SaveJobTitleAsync(null, body, IfMatch.Any, ct);
            ETags.Set(http, t.Version);
            return Results.Created($"/api/v1/adm/job-titles/{t.Id}", t);
        }).WithName("CreateJobTitle");
        adm.MapPut("/job-titles/{id:guid}", async (Guid id, SaveJobTitleRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var t = await h.SaveJobTitleAsync(id, body, Match(http), ct);
            return Versioned(http, t, t.Version);
        }).WithName("UpdateJobTitle");
        adm.MapDelete("/job-titles/{id:guid}", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            await h.DeleteJobTitleAsync(id, Match(http), ct);
            return Results.NoContent();
        }).WithName("DeleteJobTitle");

        adm.MapGet("/groups", async (OrgHandlers h, CancellationToken ct) => Results.Ok(await h.GroupsAsync(ct))).WithName("ListGroups");
        adm.MapGet("/groups/{id:guid}", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var g = await h.GroupAsync(id, ct);
            return Versioned(http, g, g.Group.Version);
        }).WithName("GetGroup");
        adm.MapPost("/groups", async (SaveGroupRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var g = await h.SaveGroupAsync(null, body, IfMatch.Any, ct);
            ETags.Set(http, g.Version);
            return Results.Created($"/api/v1/adm/groups/{g.Id}", g);
        }).WithName("CreateGroup");
        adm.MapPut("/groups/{id:guid}", async (Guid id, SaveGroupRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var g = await h.SaveGroupAsync(id, body, Match(http), ct);
            return Versioned(http, g, g.Version);
        }).WithName("UpdateGroup");
        adm.MapPost("/groups/{id:guid}/members", async (Guid id, GroupMembersRequest body, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            var g = await h.ChangeMembersAsync(id, body, ct);
            return Versioned(http, g, g.Group.Version);
        }).WithName("ChangeGroupMembers");
        adm.MapDelete("/groups/{id:guid}", async (Guid id, HttpContext http, OrgHandlers h, CancellationToken ct) =>
        {
            await h.DeleteGroupAsync(id, Match(http), ct);
            return Results.NoContent();
        }).WithName("DeleteGroup");
    }

    private static void MapDocSetup(RouteGroupBuilder adm)
    {
        adm.MapGet("/document-types", async (bool? includeInactive, DocSetupHandlers h, CancellationToken ct) =>
            Results.Ok(await h.TypesAsync(includeInactive ?? false, ct))).WithName("ListDocumentTypes");
        adm.MapGet("/document-types/{code}", async (string code, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var t = await h.TypeAsync(code, ct);
            return Versioned(http, t, t.Version);
        }).WithName("GetDocumentType");
        adm.MapGet("/document-types/{code}/preview-id", async (string code, string? dept, DocSetupHandlers h, CancellationToken ct) =>
            Results.Ok(await h.PreviewIdAsync(code, dept, ct))).WithName("PreviewDocumentId");
        adm.MapGet("/template-options", async (DocSetupHandlers h, CancellationToken ct) => Results.Ok(await h.TemplateOptionsAsync(ct))).WithName("ListTemplateOptions");
        adm.MapPost("/document-types", async (SaveDocumentTypeRequest body, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var t = await h.SaveTypeAsync(null, body, IfMatch.Any, ct);
            ETags.Set(http, t.Version);
            return Results.Created($"/api/v1/adm/document-types/{t.Code}", t);
        }).WithName("CreateDocumentType");
        adm.MapPut("/document-types/{code}", async (string code, SaveDocumentTypeRequest body, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var t = await h.SaveTypeAsync(code, body, Match(http), ct);
            return Versioned(http, t, t.Version);
        }).WithName("UpdateDocumentType");
        adm.MapPost("/document-types/{code}/activate", async (string code, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var t = await h.SetTypeActiveAsync(code, true, Match(http), ct);
            return Versioned(http, t, t.Version);
        }).WithName("ActivateDocumentType");
        adm.MapPost("/document-types/{code}/deactivate", async (string code, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var t = await h.SetTypeActiveAsync(code, false, Match(http), ct);
            return Versioned(http, t, t.Version);
        }).WithName("DeactivateDocumentType");
        adm.MapDelete("/document-types/{code}", async (string code, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            await h.DeleteTypeAsync(code, Match(http), ct);
            return Results.NoContent();
        }).WithName("DeleteDocumentType");

        adm.MapGet("/metadata-fields", async (bool? includeInactive, DocSetupHandlers h, CancellationToken ct) =>
            Results.Ok(await h.FieldsAsync(includeInactive ?? false, ct))).WithName("ListMetadataFields");
        adm.MapPost("/metadata-fields", async (SaveMetadataFieldRequest body, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var f = await h.SaveFieldAsync(null, body, IfMatch.Any, ct);
            ETags.Set(http, f.Version);
            return Results.Created($"/api/v1/adm/metadata-fields/{f.Id}", f);
        }).WithName("CreateMetadataField");
        adm.MapPut("/metadata-fields/{id:guid}", async (Guid id, SaveMetadataFieldRequest body, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var f = await h.SaveFieldAsync(id, body, Match(http), ct);
            return Versioned(http, f, f.Version);
        }).WithName("UpdateMetadataField");
        adm.MapPost("/metadata-fields/{id:guid}/activate", async (Guid id, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var f = await h.SetFieldActiveAsync(id, true, Match(http), ct);
            return Versioned(http, f, f.Version);
        }).WithName("ActivateMetadataField");
        adm.MapPost("/metadata-fields/{id:guid}/deactivate", async (Guid id, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var f = await h.SetFieldActiveAsync(id, false, Match(http), ct);
            return Versioned(http, f, f.Version);
        }).WithName("DeactivateMetadataField");
        adm.MapDelete("/metadata-fields/{id:guid}", async (Guid id, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            await h.DeleteFieldAsync(id, Match(http), ct);
            return Results.NoContent();
        }).WithName("DeleteMetadataField");

        adm.MapGet("/categories", async (DocSetupHandlers h, CancellationToken ct) => Results.Ok(await h.CategoriesAsync(ct))).WithName("ListCategories");
        adm.MapPost("/categories", async (SaveCategoryRequest body, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var c = await h.SaveCategoryAsync(null, body, IfMatch.Any, ct);
            ETags.Set(http, c.Version);
            return Results.Created($"/api/v1/adm/categories/{c.Id}", c);
        }).WithName("CreateCategory");
        adm.MapPut("/categories/{id:guid}", async (Guid id, SaveCategoryRequest body, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var c = await h.SaveCategoryAsync(id, body, Match(http), ct);
            return Versioned(http, c, c.Version);
        }).WithName("UpdateCategory");
        adm.MapDelete("/categories/{id:guid}", async (Guid id, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            await h.DeleteCategoryAsync(id, Match(http), ct);
            return Results.NoContent();
        }).WithName("DeleteCategory");

        adm.MapGet("/tags", async (string? q, DocSetupHandlers h, CancellationToken ct) => Results.Ok(await h.TagsAsync(q, ct))).WithName("ListTags");
        adm.MapPost("/tags", async (CreateTagRequest body, DocSetupHandlers h, CancellationToken ct) =>
        {
            var (tag, created) = await h.CreateTagAsync(body, ct);
            return created ? Results.Created($"/api/v1/adm/tags/{tag.Id}", tag) : Results.Ok(tag);
        }).WithName("CreateTag");
        adm.MapDelete("/tags/{id:guid}", async (Guid id, DocSetupHandlers h, CancellationToken ct) =>
        {
            await h.DeleteTagAsync(id, ct);
            return Results.NoContent();
        }).WithName("DeleteTag");

        adm.MapGet("/classifications", async (DocSetupHandlers h, CancellationToken ct) => Results.Ok(await h.ClassificationsAsync(ct))).WithName("ListClassifications");
        adm.MapPut("/classifications/{key}", async (string key, SaveClassificationRequest body, HttpContext http, DocSetupHandlers h, CancellationToken ct) =>
        {
            var c = await h.SaveClassificationAsync(key, body, Match(http), ct);
            return Versioned(http, c, c.Version);
        }).WithName("UpdateClassification");
    }

    private static void MapTimeRules(RouteGroupBuilder adm)
    {
        adm.MapGet("/calendar", async (int? year, HttpContext http, TimeRuleHandlers h, CancellationToken ct) =>
        {
            var c = await h.CalendarAsync(year, ct);
            return Versioned(http, c, c.Version);
        }).WithName("GetCalendar");
        adm.MapPut("/calendar", async (SaveCalendarRequest body, HttpContext http, TimeRuleHandlers h, CancellationToken ct) =>
        {
            var c = await h.SaveCalendarAsync(body, Match(http), ct);
            return Versioned(http, c, c.Version);
        }).WithName("SaveCalendar");
        adm.MapPost("/calendar/holidays", async (CreateHolidayRequest body, HttpContext http, TimeRuleHandlers h, CancellationToken ct) =>
        {
            var c = await h.AddHolidayAsync(body, ct);
            ETags.Set(http, c.Version);
            return Results.Created("/api/v1/adm/calendar", c);
        }).WithName("AddHoliday");
        adm.MapDelete("/calendar/holidays/{id:guid}", async (Guid id, HttpContext http, TimeRuleHandlers h, CancellationToken ct) =>
        {
            var c = await h.DeleteHolidayAsync(id, ct);
            return Versioned(http, c, c.Version);
        }).WithName("DeleteHoliday");
        adm.MapGet("/calendar/compute", async (DateOnly from, int add, bool? workingDays, TimeRuleHandlers h, CancellationToken ct) =>
            Results.Ok(await h.ComputeAsync(from, add, workingDays ?? true, ct))).WithName("ComputeDate");

        adm.MapGet("/reminder-policies", async (TimeRuleHandlers h, CancellationToken ct) => Results.Ok(await h.PoliciesAsync(ct))).WithName("ListReminderPolicies");
        adm.MapPut("/reminder-policies/{kind}", async (string kind, SaveReminderPolicyRequest body, HttpContext http, TimeRuleHandlers h, CancellationToken ct) =>
        {
            var p = await h.SavePolicyAsync(kind, body, Match(http), ct);
            return Versioned(http, p, p.Version);
        }).WithName("SaveReminderPolicy");
        adm.MapPost("/reminder-policies/preview", async (PreviewReminderRequest body, TimeRuleHandlers h, CancellationToken ct) =>
            Results.Ok(await h.PreviewAsync(body, ct))).WithName("PreviewReminderPolicy");
    }

    private static void MapBrandingAndHistory(RouteGroupBuilder adm)
    {
        adm.MapGet("/branding", async (HttpContext http, BrandingHandlers h, CancellationToken ct) =>
        {
            var b = await h.GetForAdminAsync(ct);
            return Versioned(http, b, b.Version);
        }).WithName("GetBranding");
        adm.MapPut("/branding", async (SaveBrandingRequest body, HttpContext http, BrandingHandlers h, CancellationToken ct) =>
        {
            var b = await h.SaveAsync(body, Match(http), ct);
            return Versioned(http, b, b.Version);
        }).WithName("SaveBranding");

        adm.MapGet("/config-versions", async (string? area, DateTimeOffset? from, DateTimeOffset? to, string? cursor, int? limit, ConfigHistory h, CancellationToken ct) =>
            Results.Ok(await h.ListAsync(area, from, to, cursor, limit, ct))).WithName("ListConfigVersions");
        adm.MapGet("/config-versions/areas", (ConfigHistory h) => Results.Ok(h.VisibleAreas())).WithName("ListConfigAreas");
        adm.MapGet("/config-versions/{id:guid}", async (Guid id, ConfigHistory h, CancellationToken ct) => Results.Ok(await h.GetAsync(id, ct))).WithName("GetConfigVersion");
        adm.MapGet("/config-versions/{id:guid}/diff", async (Guid id, Guid? against, ConfigHistory h, CancellationToken ct) =>
            Results.Ok(await h.DiffAsync(id, against, ct))).WithName("DiffConfigVersion");
        adm.MapGet("/config-versions/{id:guid}/rollback-preview", async (Guid id, ConfigHistory h, CancellationToken ct) =>
            Results.Ok(await h.PreviewRollbackAsync(id, ct))).WithName("PreviewConfigRollback");
        adm.MapPost("/config-versions/{id:guid}/rollback", async (Guid id, ConfigHistory h, CancellationToken ct) =>
            Results.Ok(await h.RollbackAsync(id, ct))).WithName("RollbackConfigVersion");
    }
}
