using Epms.Modules.Iam.Domain;

namespace Epms.Modules.Iam.Infrastructure;

/// <summary>
/// The rest of the demo organisation (M09 §11). The named people in nour-users.json are a small part of Nour's staff; the mockup's unit
/// headcounts add up to 2,480 active internal people. This fills each unit up to its headcount with generated staff, so audience counts,
/// org headcounts and campaign numbers match the mockup. It also adds 46 interns and brings the "IT contractors" group to 38 people.
/// Deterministic: the same seed always produces the same people.
/// </summary>
internal static class NourWorkforce
{
    public sealed record Person(string Handle, string NameEn, string NameAr, string TitleEn, string TitleAr, string Email, string UnitCode,
        string UnitEn, string UnitAr, string Manager, string EmploymentType, int LastActiveDays);

    /// <summary>Unit, names, head and headcount (mockup data/mock.js → orgUnits).</summary>
    public static readonly (string Code, string En, string Ar, string Head, int Headcount)[] Units =
    [
        ("EXE", "Executive Office", "المكتب التنفيذي", "u30", 42), ("FIN", "Finance", "المالية", "u02", 186),
        ("HR", "Human Resources", "الموارد البشرية", "u12", 94), ("IT", "Information Technology", "تقنية المعلومات", "u14", 238),
        ("LEG", "Legal", "الشؤون القانونية", "u04", 38), ("CMP", "Compliance", "الالتزام", "u06", 27),
        ("OPS", "Operations", "العمليات", "u20", 712), ("PRC", "Procurement", "المشتريات", "u22", 64),
        ("SAL", "Sales", "المبيعات", "u24", 418), ("MKT", "Marketing", "التسويق", "u26", 86),
        ("RSK", "Risk Management", "إدارة المخاطر", "u28", 31), ("CC", "Customer Care", "خدمة العملاء", "u32", 544),
    ];

    /// <summary>Interns per unit (46 in all), counted inside the unit headcount.</summary>
    private static readonly Dictionary<string, int> Interns = new() { ["OPS"] = 14, ["CC"] = 12, ["SAL"] = 8, ["IT"] = 6, ["FIN"] = 4, ["MKT"] = 2 };

    /// <summary>Active external people in IT ("IT contractors" group: IT + external), on top of the internal headcount.</summary>
    public const int ItContractors = 38;

    private static readonly (string En, string Ar)[] First =
    [
        ("Ahmed", "أحمد"), ("Mohammed", "محمد"), ("Abdulaziz", "عبدالعزيز"), ("Saud", "سعود"), ("Fahad", "فهد"), ("Majed", "ماجد"), ("Turki", "تركي"),
        ("Bandar", "بندر"), ("Sultan", "سلطان"), ("Nasser", "ناصر"), ("Hamad", "حمد"), ("Rakan", "راكان"), ("Ziyad", "زياد"), ("Mishal", "مشعل"),
        ("Yazeed", "يزيد"), ("Hassan", "حسن"), ("Ali", "علي"), ("Omar", "عمر"), ("Saleh", "صالح"), ("Waleed", "وليد"), ("Rana", "رنا"),
        ("Sara", "سارة"), ("Reem", "ريم"), ("Hessa", "حصة"), ("Lama", "لمى"), ("Maha", "مها"), ("Abeer", "عبير"), ("Hind", "هند"), ("Latifa", "لطيفة"),
        ("Rawan", "روان"), ("Shahad", "شهد"), ("Joud", "جود"), ("Deema", "ديما"), ("Wejdan", "وجدان"), ("Ghada", "غادة"), ("Areej", "أريج"),
        ("Asma", "أسماء"), ("Amal", "أمل"), ("Mona", "منى"), ("Razan", "رزان"),
    ];

    private static readonly (string En, string Ar)[] Family =
    [
        ("Al-Qahtani", "القحطاني"), ("Al-Ghamdi", "الغامدي"), ("Al-Harbi", "الحربي"), ("Al-Mutairi", "المطيري"), ("Al-Shahrani", "الشهراني"),
        ("Al-Dossary", "الدوسري"), ("Al-Shehri", "الشهري"), ("Al-Anazi", "العنزي"), ("Al-Zahrani", "الزهراني"), ("Al-Malki", "المالكي"),
        ("Al-Subaie", "السبيعي"), ("Al-Rashidi", "الرشيدي"), ("Al-Juhani", "الجهني"), ("Al-Balawi", "البلوي"), ("Al-Asmari", "الأسمري"),
        ("Al-Shammari", "الشمري"), ("Al-Hazmi", "الحازمي"), ("Al-Saadi", "السعدي"), ("Al-Faifi", "الفيفي"), ("Al-Yami", "اليامي"),
        ("Al-Khaldi", "الخالدي"), ("Al-Omari", "العمري"), ("Al-Amri", "العمري"), ("Al-Sharif", "الشريف"), ("Al-Ruwaili", "الرويلي"),
        ("Al-Tamimi", "التميمي"), ("Al-Sulaiman", "السليمان"), ("Al-Nasser", "الناصر"), ("Al-Bishi", "البيشي"), ("Al-Qarni", "القرني"),
    ];

    private static readonly Dictionary<string, (string En, string Ar)[]> Titles = new()
    {
        ["EXE"] = [("Executive Assistant", "مساعد تنفيذي"), ("Strategy Analyst", "محلل استراتيجية"), ("Office Coordinator", "منسق مكتب")],
        ["FIN"] = [("Accountant", "محاسب"), ("Financial Analyst", "محلل مالي"), ("Payroll Specialist", "أخصائي رواتب")],
        ["HR"] = [("HR Specialist", "أخصائي موارد بشرية"), ("Recruiter", "أخصائي توظيف"), ("Training Coordinator", "منسق تدريب")],
        ["IT"] = [("Software Engineer", "مهندس برمجيات"), ("Systems Administrator", "مسؤول أنظمة"), ("Service Desk Analyst", "محلل الدعم الفني")],
        ["LEG"] = [("Legal Counsel", "مستشار قانوني"), ("Paralegal", "مساعد قانوني"), ("Contracts Specialist", "أخصائي عقود")],
        ["CMP"] = [("Compliance Analyst", "محلل التزام"), ("Compliance Officer", "مسؤول التزام"), ("Regulatory Specialist", "أخصائي تنظيمي")],
        ["OPS"] = [("Operations Officer", "مسؤول عمليات"), ("Shift Supervisor", "مشرف مناوبة"), ("Logistics Coordinator", "منسق لوجستي")],
        ["PRC"] = [("Buyer", "مسؤول مشتريات"), ("Procurement Analyst", "محلل مشتريات"), ("Vendor Coordinator", "منسق موردين")],
        ["SAL"] = [("Account Manager", "مدير حسابات"), ("Sales Executive", "تنفيذي مبيعات"), ("Sales Coordinator", "منسق مبيعات")],
        ["MKT"] = [("Marketing Specialist", "أخصائي تسويق"), ("Content Writer", "كاتب محتوى"), ("Brand Coordinator", "منسق علامة تجارية")],
        ["RSK"] = [("Risk Analyst", "محلل مخاطر"), ("Business Continuity Analyst", "محلل استمرارية الأعمال"), ("Risk Officer", "مسؤول مخاطر")],
        ["CC"] = [("Customer Care Agent", "موظف خدمة عملاء"), ("Quality Analyst", "محلل جودة"), ("Team Leader", "قائد فريق")],
    };

    /// <summary>
    /// The generated people. <paramref name="activeInternal"/> holds the active internal people already seeded per unit, and
    /// <paramref name="activeItExternal"/> the active external people already in IT.
    /// </summary>
    public static List<Person> Generate(IReadOnlyDictionary<string, int> activeInternal, int activeItExternal)
    {
        var people = new List<Person>();
        var n = 0;
        foreach (var (code, en, ar, head, headcount) in Units)
        {
            var missing = headcount - activeInternal.GetValueOrDefault(code);
            var interns = Math.Min(Interns.GetValueOrDefault(code), Math.Max(0, missing));
            for (var i = 0; i < missing; i++)
            {
                n++;
                var intern = i < interns;
                var (tEn, tAr) = intern ? ("Intern", "متدرب") : Titles[code][n % Titles[code].Length];
                people.Add(Make(n, code, en, ar, head, tEn, tAr, intern ? EmploymentTypes.Intern : EmploymentTypes.Employee));
            }
        }
        for (var i = activeItExternal; i < ItContractors; i++)
        {
            n++;
            people.Add(Make(n, "IT", "Information Technology", "تقنية المعلومات", "u14", "IT Contractor", "متعاقد تقنية", EmploymentTypes.External));
        }
        return people;
    }

    private static Person Make(int n, string code, string unitEn, string unitAr, string head, string titleEn, string titleAr, string kind)
    {
        // Two coprime strides spread the name pairs, so neighbours in a unit rarely share a first or family name.
        var (fEn, fAr) = First[n * 7 % First.Length];
        var (lEn, lAr) = Family[n * 11 % Family.Length];
        var local = $"{fEn}.{lEn.Replace("Al-", "al")}".ToLowerInvariant();
        var domain = kind == EmploymentTypes.External ? "partner.example" : "nour.example";
        return new Person($"w{n:D4}", $"{fEn} {lEn}", $"{fAr} {lAr}", titleEn, titleAr, $"{local}.{n:D4}@{domain}", code, unitEn, unitAr, head, kind,
            n * 13 % 30);
    }
}
