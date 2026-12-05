using Epms.Kernel.Api;
using Epms.Kernel.Security;
using Epms.Modules.Adm.Contracts;

namespace Epms.Modules.Adm.Application;

/// <summary>The If-Match header of a write, checked against the current version (API-05: 428 when missing, 412 when stale).</summary>
public readonly record struct IfMatch(string? Header)
{
    public static readonly IfMatch Any = new("*");

    public void Check(long currentVersion)
    {
        if (string.IsNullOrWhiteSpace(Header)) throw new EpmsProblemException(428, "precondition_required");
        var tags = Header.Split(',').Select(t => t.Trim().Replace("W/", "", StringComparison.Ordinal));
        if (!tags.Contains(ETags.For(currentVersion)) && !tags.Contains("*")) throw new PreconditionFailedException();
    }
}

internal static class Check
{
    public static void Any(IPermissionService p, params string[] keys)
    {
        if (keys.Any(p.Has)) return;
        p.Require(keys[0]);
    }

    public static void Names(string? en, string? ar, Dictionary<string, string[]> errors, string enKey = "nameEn", string arKey = "nameAr", int max = 120)
    {
        if (string.IsNullOrWhiteSpace(en)) errors[enKey] = ["required"];
        else if (en.Trim().Length > max) errors[enKey] = [$"max {max}"];
        if (string.IsNullOrWhiteSpace(ar)) errors[arKey] = ["required"];
        else if (ar.Trim().Length > max) errors[arKey] = [$"max {max}"];
    }

    public static void Throw(Dictionary<string, string[]> errors, int status = 400, string code = "validation_failed")
    {
        if (errors.Count > 0) throw new EpmsProblemException(status, code, errors);
    }

    /// <summary>409 in_use with the counts that block the delete, so the UI can show them and offer deactivate.</summary>
    public static void NotInUse(params (string What, int Count)[] usage)
    {
        var used = usage.Where(u => u.Count > 0).ToDictionary(u => u.What, u => new[] { u.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) });
        if (used.Count > 0) throw new EpmsProblemException(409, "in_use", used);
    }

    public static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

internal static class AdmErrors
{
    public static void Register()
    {
        Epms.Kernel.Api.ErrorCatalog.Register("in_use", "This item is in use, so it can't be deleted. Deactivate it instead.", "هذا العنصر مستخدم ولا يمكن حذفه. يمكنك تعطيله بدلًا من ذلك.");
        Epms.Kernel.Api.ErrorCatalog.Register("cycle", "A unit can't be placed under itself or one of its own sub-units.", "لا يمكن وضع إدارة تحت نفسها أو تحت إحدى إداراتها الفرعية.");
        Epms.Kernel.Api.ErrorCatalog.Register("code_taken", "This code is already used.", "هذا الرمز مستخدم بالفعل.");
        Epms.Kernel.Api.ErrorCatalog.Register("code_immutable", "The code can't change after creation.", "لا يمكن تغيير الرمز بعد الإنشاء.");
        Epms.Kernel.Api.ErrorCatalog.Register("name_taken", "An item with this name already exists.", "يوجد عنصر بهذا الاسم.");
        Epms.Kernel.Api.ErrorCatalog.Register("has_active_children", "Deactivate or move its sub-units first.", "عطّل الإدارات الفرعية أو انقلها أولًا.");
        Epms.Kernel.Api.ErrorCatalog.Register("pattern_needs_number", "The ID pattern needs a running number such as {####}.", "نمط المعرّف يحتاج رقمًا متسلسلًا مثل {####}.");
        Epms.Kernel.Api.ErrorCatalog.Register("invalid_pattern", "The ID pattern isn't valid.", "نمط المعرّف غير صالح.");
        Epms.Kernel.Api.ErrorCatalog.Register("type_change_in_use", "Documents already have values for this field, so its type can't change. Deactivate it and add a new field.", "توجد وثائق لها قيم في هذا الحقل، لذلك لا يمكن تغيير نوعه. عطّله وأضف حقلًا جديدًا.");
        Epms.Kernel.Api.ErrorCatalog.Register("locked_flag", "This rule is fixed for restricted documents.", "هذه القاعدة ثابتة للوثائق المقيدة.");
        Epms.Kernel.Api.ErrorCatalog.Register("contrast", "This colour doesn't have enough contrast with white text.", "هذا اللون لا يحقق تباينًا كافيًا مع النص الأبيض.");
        Epms.Kernel.Api.ErrorCatalog.Register("font_not_allowed", "This font isn't available.", "هذا الخط غير متاح.");
        Epms.Kernel.Api.ErrorCatalog.Register("invalid_reminder_policy", "One or more reminder steps aren't valid.", "خطوة أو أكثر من خطوات التذكير غير صالحة.");
        Epms.Kernel.Api.ErrorCatalog.Register("rollback_not_supported", "This change can't be rolled back here.", "لا يمكن استرجاع هذا التغيير هنا.");
        Epms.Kernel.Api.ErrorCatalog.Register("no_previous_version", "There is no earlier version to roll back to.", "لا يوجد إصدار سابق للاسترجاع.");
        Epms.Kernel.Api.ErrorCatalog.Register("different_object", "These versions belong to different items.", "هذه الإصدارات تخص عناصر مختلفة.");
        Epms.Kernel.Api.ErrorCatalog.Register("logo_not_clean", "The logo is still being scanned or was rejected.", "الشعار ما زال قيد الفحص أو رُفض.");
        Epms.Kernel.Api.ErrorCatalog.Register("invalid_logo", "The logo must be an SVG or PNG image of at most 1 MB.", "يجب أن يكون الشعار صورة SVG أو PNG بحجم لا يتجاوز 1 ميجابايت.");
        Epms.Kernel.Api.ErrorCatalog.Register("unknown_document_type", "Unknown document type.", "نوع وثيقة غير معروف.");
        Epms.Kernel.Api.ErrorCatalog.Register("invalid_tag", "Tags use letters, numbers and dashes.", "الوسوم تتكون من حروف وأرقام وشرطات.");
    }
}

internal static class Snap
{
    public static T? Read<T>(string? json) where T : class => json is null ? null : System.Text.Json.JsonSerializer.Deserialize<T>(json, ConfigHistory.Json);
}

internal static class Perms
{
    public static readonly string[] Org = [AdmPermissions.ConfigOrg];
    public static readonly string[] Documents = [AdmPermissions.ConfigDocuments];
}
