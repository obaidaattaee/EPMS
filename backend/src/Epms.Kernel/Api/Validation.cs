using System.Globalization;
using FluentValidation;

namespace Epms.Kernel.Api;

/// <summary>Bilingual field labels for validation messages. The message language follows the request culture (Accept-Language).</summary>
public static class ValidationLabels
{
    public static IRuleBuilderOptions<T, TProperty> Label<T, TProperty>(this IRuleBuilderOptions<T, TProperty> rule, string en, string ar) =>
        rule.WithName(_ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ar" ? ar : en);
}
