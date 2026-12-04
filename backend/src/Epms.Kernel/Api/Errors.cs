using System.Diagnostics;
using System.Globalization;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Epms.Kernel.Api;

/// <summary>A failure with a stable machine code, mapped to RFC 9457 Problem Details.</summary>
public class EpmsProblemException(int status, string code, IDictionary<string, string[]>? errors = null, string? detail = null)
    : Exception(code)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IDictionary<string, string[]>? Errors { get; } = errors;
    public string? Detail { get; } = detail;
}

public sealed class ForbiddenException(string code = "forbidden") : EpmsProblemException(403, code);
public sealed class NotFoundException(string code = "not_found") : EpmsProblemException(404, code);
public sealed class ConflictException(string code = "conflict") : EpmsProblemException(409, code);
public sealed class PreconditionFailedException() : EpmsProblemException(412, "precondition_failed");
public sealed class ValidationFailedException(IDictionary<string, string[]> errors) : EpmsProblemException(400, "validation_failed", errors);

/// <summary>UI language of the request: "ar" when Accept-Language prefers Arabic, else "en".</summary>
public static class RequestLanguage
{
    public static string Of(HttpContext? ctx)
    {
        var header = ctx?.Request.Headers.AcceptLanguage.ToString();
        if (string.IsNullOrEmpty(header)) return "en";
        var first = header.Split(',')[0].Trim();
        return first.StartsWith("ar", StringComparison.OrdinalIgnoreCase) ? "ar" : "en";
    }

    public static CultureInfo Culture(string lang) => CultureInfo.GetCultureInfo(lang == "ar" ? "ar" : "en");
}

/// <summary>Stable error codes and their EN/AR titles. Modules add their own via <see cref="Register"/>.</summary>
public static class ErrorCatalog
{
    private static readonly Dictionary<string, (string En, string Ar)> Titles = new(StringComparer.Ordinal)
    {
        ["validation_failed"] = ("One or more fields are invalid.", "بعض الحقول غير صحيحة."),
        ["forbidden"] = ("You don't have permission to do this.", "ليس لديك صلاحية لتنفيذ هذا الإجراء."),
        ["unauthenticated"] = ("Sign in to continue.", "سجّل الدخول للمتابعة."),
        ["not_found"] = ("The item was not found.", "العنصر غير موجود."),
        ["conflict"] = ("The request conflicts with the current state.", "الطلب يتعارض مع الحالة الحالية."),
        ["precondition_failed"] = ("The item changed since you loaded it. Reload and try again.", "تغيّر العنصر منذ تحميله. أعد التحميل وحاول مرة أخرى."),
        ["precondition_required"] = ("An If-Match header is required.", "ترويسة If-Match مطلوبة."),
        ["idempotency_key_reused"] = ("This Idempotency-Key was already used with a different request.", "استُخدم مفتاح منع التكرار مع طلب مختلف."),
        ["rate_limited"] = ("Too many requests. Try again shortly.", "طلبات كثيرة. حاول بعد قليل."),
        ["tenant_not_found"] = ("This organization was not found.", "لم يتم العثور على هذه الجهة."),
        ["tenant_mismatch"] = ("Your account belongs to a different organization.", "حسابك يتبع جهة أخرى."),
        ["tenant_suspended"] = ("This organization is suspended.", "هذه الجهة موقوفة."),
        ["tenant_required"] = ("Open the app from your organization's address.", "افتح التطبيق من عنوان جهتك."),
        ["feature_disabled"] = ("This feature is not enabled.", "هذه الميزة غير مفعّلة."),
        ["file_not_clean"] = ("The file is not available yet.", "الملف غير متاح بعد."),
        ["file_rejected"] = ("The file was rejected by the malware scan.", "رُفض الملف في فحص البرمجيات الخبيثة."),
        ["file_too_large"] = ("The file is too large.", "حجم الملف كبير جدًا."),
        ["file_type_not_allowed"] = ("This file type is not allowed.", "نوع الملف غير مسموح."),
        ["link_expired"] = ("This link has expired.", "انتهت صلاحية الرابط."),
        ["invalid_cursor"] = ("The page cursor is invalid.", "مؤشر الصفحة غير صالح."),
        ["import_invalid_state"] = ("The import can't do this in its current state.", "لا يمكن تنفيذ ذلك على عملية الاستيراد في حالتها الحالية."),
        ["unknown_importer"] = ("Unknown importer.", "نوع استيراد غير معروف."),
        ["unknown_user"] = ("Your account isn't set up in this organization.", "حسابك غير مُعد في هذه الجهة."),
        ["account_inactive"] = ("Your account is not active. Contact your administrator.", "حسابك غير نشط. تواصل مع مسؤول النظام."),
        ["session_expired"] = ("Your session expired. Sign in again.", "انتهت جلستك. سجّل الدخول مرة أخرى."),
        ["internal_error"] = ("Something went wrong. Try again.", "حدث خطأ. حاول مرة أخرى."),
    };

    public static void Register(string code, string en, string ar) => Titles[code] = (en, ar);

    public static string Title(string code, string lang) =>
        Titles.TryGetValue(code, out var t) ? (lang == "ar" ? t.Ar : t.En) : code;
}

internal sealed class ProblemExceptionHandler(ILogger<ProblemExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext ctx, Exception exception, CancellationToken ct)
    {
        var lang = RequestLanguage.Of(ctx);
        int status;
        string code;
        IDictionary<string, string[]>? errors = null;
        string? detail = null;

        switch (exception)
        {
            case EpmsProblemException p:
                (status, code, errors, detail) = (p.Status, p.Code, p.Errors, p.Detail);
                break;
            case ValidationException v:
                (status, code) = (400, "validation_failed");
                errors = v.Errors.GroupBy(e => JsonName(e.PropertyName))
                    .ToDictionary(g => g.Key, g => g.Select(e => e.ErrorMessage).ToArray());
                break;
            case Tenancy.TenantMissingException:
                (status, code) = (400, "tenant_required");
                break;
            case BadHttpRequestException b:
                (status, code) = (b.StatusCode, b.StatusCode == 413 ? "file_too_large" : "validation_failed");
                break;
            default:
                (status, code) = (500, "internal_error");
                logger.LogError(exception, "Unhandled exception");
                break;
        }

        await WriteAsync(ctx, status, code, lang, errors, detail);
        return true;
    }

    internal static async Task WriteAsync(HttpContext ctx, int status, string code, string lang,
        IDictionary<string, string[]>? errors = null, string? detail = null)
    {
        var problem = new ProblemDetails
        {
            Status = status,
            Title = ErrorCatalog.Title(code, lang),
            Type = $"https://epms.dev/problems/{code}",
            Detail = detail,
            Instance = ctx.Request.Path,
        };
        problem.Extensions["code"] = code;
        problem.Extensions["traceId"] = Activity.Current?.TraceId.ToString() ?? ctx.TraceIdentifier;
        if (errors is not null) problem.Extensions["errors"] = errors;
        ctx.Response.StatusCode = status;
        await ctx.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
    }

    private static string JsonName(string name) =>
        string.IsNullOrEmpty(name) ? "" : char.ToLowerInvariant(name[0]) + name[1..];
}
