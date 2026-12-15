using Epms.Modules.Notifications.Contracts;

namespace Epms.Modules.Notifications.Domain;

public sealed record TemplateText(string SubjectEn, string SubjectAr, string BodyEn, string BodyAr);

/// <summary>
/// Platform default templates (EN + AR) for every catalogue event. E-mail bodies use the template markdown; the layout adds the tenant
/// header, the "Open in EPMS" button with <c>{{deep_link}}</c> and the confidentiality footer. In-app templates are the title only.
/// Tenants get a copy on first edit (version 1 = this text).
/// </summary>
public static class DefaultTemplates
{
    private static readonly Dictionary<string, (string TitleEn, string TitleAr, string BodyEn, string BodyAr)> Texts = new(StringComparer.Ordinal)
    {
        ["auth.new_device"] = ("New sign-in to your account", "تسجيل دخول جديد إلى حسابك",
            "Hello {{user.first_name}},\n\nYour {{tenant.name}} account was signed in from a device we haven't seen before: {{device}} ({{ip}}) at {{signed_in_at}}. If this wasn't you, change your password and tell your administrator.",
            "مرحبًا {{user.first_name}}،\n\nسُجّل الدخول إلى حسابك في {{tenant.name}} من جهاز لم نره من قبل: {{device}} ({{ip}}) في {{signed_in_at}}. إن لم تكن أنت، غيّر كلمة المرور وأبلغ مسؤول النظام."),
        ["attestation.assigned"] = ("Action needed: acknowledge {{document.title}}", "إجراء مطلوب: الإقرار بـ {{document.title}}",
            "Hello {{user.first_name}},\n\nPlease read and acknowledge **{{document.title}}** ({{document.id}}) by {{due_date}}.",
            "مرحبًا {{user.first_name}}،\n\nيُرجى قراءة **{{document.title}}** ({{document.id}}) والإقرار بها قبل {{due_date}}."),
        ["attestation.reminder"] = ("Reminder: acknowledge {{document.title}}", "تذكير: الإقرار بـ {{document.title}}",
            "Hello {{user.first_name}},\n\nYour acknowledgment of **{{document.title}}** is due on {{due_date}} ({{days_left}} days left).",
            "مرحبًا {{user.first_name}}،\n\nموعد إقرارك بـ **{{document.title}}** هو {{due_date}} (متبقٍّ {{days_left}} أيام)."),
        ["attestation.overdue_escalation"] = ("Overdue acknowledgment in your team: {{document.title}}", "إقرار متأخر في فريقك: {{document.title}}",
            "Hello {{user.first_name}},\n\n{{employee.name}} hasn't acknowledged **{{document.title}}**. It is {{days_overdue}} days overdue.",
            "مرحبًا {{user.first_name}}،\n\nلم يُقرّ {{employee.name}} بـ **{{document.title}}**، والإقرار متأخر {{days_overdue}} أيام."),
        ["attestation.team_reminder"] = ("Reminder from your manager: {{open_count}} acknowledgments open", "تذكير من مديرك: {{open_count}} إقرارات مفتوحة",
            "{{note}}\n\nHello {{user.first_name}},\n\nYou have {{open_count}} acknowledgments open. The next one, **{{document.title}}**, is due on {{due_date}}.",
            "{{note}}\n\nمرحبًا {{user.first_name}}،\n\nلديك {{open_count}} إقرارات مفتوحة، وموعد أقربها **{{document.title}}** هو {{due_date}}."),
        ["attestation.declined"] = ("{{employee.name}} declined to acknowledge {{document.title}}", "رفض {{employee.name}} الإقرار بـ {{document.title}}",
            "Hello {{user.first_name}},\n\n{{employee.name}} declined to acknowledge **{{document.title}}** ({{document.id}}).\n\nReason: {{reason}}",
            "مرحبًا {{user.first_name}}،\n\nرفض {{employee.name}} الإقرار بـ **{{document.title}}** ({{document.id}}).\n\nالسبب: {{reason}}"),
        ["attestation.disciplinary"] = ("HR follow-up: {{employee.name}} · {{document.title}}", "متابعة الموارد البشرية: {{employee.name}} · {{document.title}}",
            "Hello {{user.first_name}},\n\n{{employee.name}} has reached the follow-up threshold for **{{document.title}}** ({{document.id}}). Please act per your policy.",
            "مرحبًا {{user.first_name}}،\n\nبلغ {{employee.name}} حد المتابعة لـ **{{document.title}}** ({{document.id}}). يُرجى التصرف وفق سياستكم."),
        ["quiz.failed_max_attempts"] = ("{{employee.name}} used every quiz attempt on {{document.title}}", "استنفد {{employee.name}} محاولات اختبار {{document.title}}",
            "Hello {{user.first_name}},\n\n{{employee.name}} has no quiz attempts left on **{{document.title}}** ({{document.id}}). Last score: {{score}} after {{attempts}} attempts.\n\nYou can grant one extra attempt from the quiz statistics.",
            "مرحبًا {{user.first_name}}،\n\nلم تتبقَّ لـ {{employee.name}} محاولات في اختبار **{{document.title}}** ({{document.id}}). آخر نتيجة: {{score}} بعد {{attempts}} محاولات.\n\nيمكنك منح محاولة إضافية من إحصاءات الاختبار."),
        ["workflow.task.assigned"] = ("Approval needed: {{document.title}} {{version}}", "مطلوب اعتماد: {{document.title}} {{version}}",
            "Hello {{user.first_name}},\n\n**{{document.title}}** {{version}} is waiting for your decision at step \"{{step}}\". Please respond by {{due_date}}.",
            "مرحبًا {{user.first_name}}،\n\nتنتظر **{{document.title}}** {{version}} قرارك في خطوة \"{{step}}\". يُرجى الرد قبل {{due_date}}."),
        ["workflow.task.reminder"] = ("Reminder: approval pending for {{document.title}}", "تذكير: اعتماد معلّق لـ {{document.title}}",
            "Hello {{user.first_name}},\n\nYour decision on **{{document.title}}** {{version}} (step \"{{step}}\") is due on {{due_date}}.",
            "مرحبًا {{user.first_name}}،\n\nموعد قرارك على **{{document.title}}** {{version}} (خطوة \"{{step}}\") هو {{due_date}}."),
        ["workflow.task.escalated"] = ("Escalated approval: {{document.title}}", "اعتماد مُصعَّد: {{document.title}}",
            "Hello {{user.first_name}},\n\nThe approval of **{{document.title}}** {{version}} assigned to {{assignee.name}} is overdue and was escalated to you.",
            "مرحبًا {{user.first_name}}،\n\nتأخر اعتماد **{{document.title}}** {{version}} المسند إلى {{assignee.name}} وتم تصعيده إليك."),
        ["workflow.decision_recorded"] = ("Decision recorded on {{document.title}}", "تم تسجيل قرار على {{document.title}}",
            "Hello {{user.first_name}},\n\n{{actor.name}} recorded the decision \"{{decision}}\" on **{{document.title}}** {{version}}.",
            "مرحبًا {{user.first_name}}،\n\nسجّل {{actor.name}} القرار \"{{decision}}\" على **{{document.title}}** {{version}}."),
        ["workflow.info_requested"] = ("More information requested on {{document.title}}", "طلب معلومات إضافية حول {{document.title}}",
            "Hello {{user.first_name}},\n\n{{actor.name}} asked for more information on **{{document.title}}** {{version}}.",
            "مرحبًا {{user.first_name}}،\n\nطلب {{actor.name}} معلومات إضافية حول **{{document.title}}** {{version}}."),
        ["workflow.returned"] = ("Returned for changes: {{document.title}}", "أُعيدت للتعديل: {{document.title}}",
            "Hello {{user.first_name}},\n\n{{actor.name}} returned **{{document.title}}** {{version}} for changes.",
            "مرحبًا {{user.first_name}}،\n\nأعاد {{actor.name}} **{{document.title}}** {{version}} للتعديل."),
        ["workflow.approved"] = ("Approved: {{document.title}} {{version}}", "تم الاعتماد: {{document.title}} {{version}}",
            "Hello {{user.first_name}},\n\n**{{document.title}}** ({{document.id}}) {{version}} completed its approval workflow and is ready to publish.",
            "مرحبًا {{user.first_name}}،\n\nاكتمل مسار اعتماد **{{document.title}}** ({{document.id}}) {{version}} وأصبحت جاهزة للنشر."),
        ["workflow.unassignable"] = ("No approver found for {{document.title}}", "لا يوجد معتمد لـ {{document.title}}",
            "Hello {{user.first_name}},\n\nThe step \"{{step}}\" of **{{document.title}}** ({{document.id}}) {{version}} has no eligible approver. It was assigned to you: please reassign it.",
            "مرحبًا {{user.first_name}}،\n\nلا يوجد معتمد مؤهل لخطوة \"{{step}}\" في **{{document.title}}** ({{document.id}}) {{version}}، فأُسندت إليك. يُرجى إعادة إسنادها."),
        ["document.published"] = ("{{document.title}} updated to {{version}}", "تحديث {{document.title}} إلى الإصدار {{version}}",
            "Hello {{user.first_name}},\n\n**{{document.title}}** ({{document.id}}) was published as {{version}}.",
            "مرحبًا {{user.first_name}}،\n\nنُشرت **{{document.title}}** ({{document.id}}) بالإصدار {{version}}."),
        ["document.retired"] = ("{{document.title}} was retired", "تم إيقاف {{document.title}}",
            "Hello {{user.first_name}},\n\n**{{document.title}}** ({{document.id}}) is no longer in force.",
            "مرحبًا {{user.first_name}}،\n\nلم تعد **{{document.title}}** ({{document.id}}) سارية."),
        ["review.due"] = ("Review due: {{document.title}}", "موعد مراجعة: {{document.title}}",
            "Hello {{user.first_name}},\n\nThe periodic review of **{{document.title}}** is due on {{due_date}}.",
            "مرحبًا {{user.first_name}}،\n\nموعد المراجعة الدورية لـ **{{document.title}}** هو {{due_date}}."),
        ["review.overdue"] = ("Review overdue: {{document.title}}", "مراجعة متأخرة: {{document.title}}",
            "Hello {{user.first_name}},\n\nThe review of **{{document.title}}** is {{days_overdue}} days overdue.",
            "مرحبًا {{user.first_name}}،\n\nمراجعة **{{document.title}}** متأخرة {{days_overdue}} أيام."),
        ["review.escalated"] = ("Escalated review: {{document.title}}", "مراجعة مُصعَّدة: {{document.title}}",
            "Hello {{user.first_name}},\n\nThe review of **{{document.title}}** ({{document.id}}), owned by {{owner.name}}, is {{days_overdue}} days overdue.",
            "مرحبًا {{user.first_name}}،\n\nمراجعة **{{document.title}}** ({{document.id}}) التي يملكها {{owner.name}} متأخرة {{days_overdue}} أيام."),
        ["review.owner_assigned"] = ("You now own {{document.title}}", "أصبحت مالك {{document.title}}",
            "Hello {{user.first_name}},\n\n**{{document.title}}** ({{document.id}}) was moved to you because {{previous_owner.name}} left. Its next review is due on {{due_date}}.",
            "مرحبًا {{user.first_name}}،\n\nنُقلت إليك **{{document.title}}** ({{document.id}}) بعد مغادرة {{previous_owner.name}}. موعد مراجعتها القادمة {{due_date}}."),
        ["review.owner_released"] = ("{{document.title}} has a new owner", "{{document.title}} لها مالك جديد",
            "Hello {{user.first_name}},\n\nOwnership of **{{document.title}}** ({{document.id}}) moved to {{new_owner.name}}.",
            "مرحبًا {{user.first_name}}،\n\nانتقلت ملكية **{{document.title}}** ({{document.id}}) إلى {{new_owner.name}}."),
        ["review.owner_unresolved"] = ("{{document.title}} has no owner", "{{document.title}} بلا مالك",
            "Hello {{user.first_name}},\n\n{{previous_owner.name}} left and no one could take over **{{document.title}}** ({{document.id}}). Assign a new owner.",
            "مرحبًا {{user.first_name}}،\n\nغادر {{previous_owner.name}} ولم يُعثر على من يتولى **{{document.title}}** ({{document.id}}). يُرجى تعيين مالك جديد."),
        ["violation.received"] = ("A new report was received ({{case.hint}})", "وصل بلاغ جديد ({{case.hint}})",
            "Hello {{user.first_name}},\n\nA new report was received ({{case.hint}}). Open EPMS to triage it.",
            "مرحبًا {{user.first_name}}،\n\nوصل بلاغ جديد ({{case.hint}}). افتح EPMS لفرزه."),
        ["violation.assigned"] = ("You were added to case {{case.ref}}", "أُضفت إلى القضية {{case.ref}}",
            "Hello {{user.first_name}},\n\nYou were added to the team of case {{case.ref}}. Open EPMS to see it.",
            "مرحبًا {{user.first_name}}،\n\nأُضفت إلى فريق القضية {{case.ref}}. افتح EPMS للاطلاع عليها."),
        ["violation.reporter_message"] = ("New message on case {{case.ref}}", "رسالة جديدة في القضية {{case.ref}}",
            "Hello {{user.first_name}},\n\nThe reporter sent a new message on case {{case.ref}}. Open EPMS to read it.",
            "مرحبًا {{user.first_name}}،\n\nأرسل المُبلِّغ رسالة جديدة في القضية {{case.ref}}. افتح EPMS لقراءتها."),
        ["violation.status_changed"] = ("Your report {{case.key}} was updated", "تحدّث بلاغك {{case.key}}",
            "Hello {{user.first_name}},\n\nYour report {{case.key}} was updated. Open EPMS to see its status.",
            "مرحبًا {{user.first_name}}،\n\nتحدّث بلاغك {{case.key}}. افتح EPMS لمعرفة حالته."),
        // exception.*: the object is the exception (its source names it "EXC-0048 <title>"); document.id is the document it concerns.
        ["exception.submitted"] = ("New exception request {{exception.id}}", "طلب استثناء جديد {{exception.id}}",
            "Hello {{user.first_name}},\n\n{{requester.name}} requested exception **{{document.title}}** on {{document.id}}.",
            "مرحبًا {{user.first_name}}،\n\nطلب {{requester.name}} الاستثناء **{{document.title}}** على {{document.id}}."),
        ["exception.decided"] = ("Your exception {{exception.id}}: {{decision}}", "طلب الاستثناء {{exception.id}}: {{decision}}",
            "Hello {{user.first_name}},\n\nA decision was recorded on exception **{{document.title}}** ({{document.id}}): {{decision}}.",
            "مرحبًا {{user.first_name}}،\n\nتم تسجيل قرار على الاستثناء **{{document.title}}** ({{document.id}}): {{decision}}."),
        ["exception.expiring"] = ("Exception {{exception.id}} expires on {{expires_on}}", "ينتهي الاستثناء {{exception.id}} في {{expires_on}}",
            "Hello {{user.first_name}},\n\nException **{{document.title}}** on {{document.id}} expires on {{expires_on}}.",
            "مرحبًا {{user.first_name}}،\n\nينتهي الاستثناء **{{document.title}}** على {{document.id}} في {{expires_on}}."),
        ["exception.expired"] = ("Exception {{exception.id}} has expired", "انتهى الاستثناء {{exception.id}}",
            "Hello {{user.first_name}},\n\nException **{{document.title}}** on {{document.id}} has expired.",
            "مرحبًا {{user.first_name}}،\n\nانتهى الاستثناء **{{document.title}}** على {{document.id}}."),
        ["framework.version_imported"] = ("{{framework.name}} {{framework.version}} affects {{document.title}}", "الإصدار {{framework.version}} من {{framework.name}} يؤثر على {{document.title}}",
            "Hello {{user.first_name}},\n\nA new version of {{framework.name}} ({{framework.version}}) changes {{change_count}} control(s) mapped to **{{document.title}}**. Please check whether the document needs an update.",
            "مرحبًا {{user.first_name}}،\n\nيغيّر الإصدار الجديد من {{framework.name}} ({{framework.version}}) {{change_count}} من الضوابط المربوطة بـ **{{document.title}}**. يُرجى التحقق مما إذا كانت الوثيقة تحتاج إلى تحديث."),
        ["mention.created"] = ("{{actor.name}} mentioned you on {{document.title}}", "أشار إليك {{actor.name}} في {{document.title}}",
            "Hello {{user.first_name}},\n\n{{actor.name}} mentioned you in a comment on **{{document.title}}** (clause {{clause.number}}).",
            "مرحبًا {{user.first_name}}،\n\nأشار إليك {{actor.name}} في تعليق على **{{document.title}}** (البند {{clause.number}})."),
        ["campaign.escalation"] = ("{{people_count}} people in your team haven't completed {{campaign.name}}", "{{people_count}} من فريقك لم يُكملوا {{campaign.name}}",
            "Hello {{user.first_name}},\n\n{{people_count}} people who report to you still have acknowledgments open in the campaign **{{campaign.name}}**: {{names}}.\n\nPlease follow up with them.",
            "مرحبًا {{user.first_name}}،\n\nلا يزال لدى {{people_count}} من فريقك إقرارات مفتوحة في حملة **{{campaign.name}}**: {{names}}.\n\nيُرجى متابعتهم."),
        ["campaign.launched"] = ("New campaign: {{campaign.name}}", "حملة جديدة: {{campaign.name}}",
            "Hello {{user.first_name}},\n\nThe campaign **{{campaign.name}}** asks you to acknowledge {{document_count}} documents by {{due_date}}.",
            "مرحبًا {{user.first_name}}،\n\nتطلب منك حملة **{{campaign.name}}** الإقرار بـ {{document_count}} وثائق قبل {{due_date}}."),
        ["question.asked"] = ("New question on {{document.title}}", "سؤال جديد على {{document.title}}",
            "Hello {{user.first_name}},\n\n{{employee.name}} asked a question about **{{document.title}}** ({{document.id}}) {{clause.number}}:\n\n> {{question}}\n\nAnswer it from the questions inbox. Good answers can become FAQs.",
            "مرحبًا {{user.first_name}}،\n\nطرح {{employee.name}} سؤالًا عن **{{document.title}}** ({{document.id}}) {{clause.number}}:\n\n> {{question}}\n\nأجب عنه من صندوق الأسئلة. يمكن أن تصبح الإجابات الجيدة أسئلة شائعة."),
        ["question.answered"] = ("Your question on {{document.title}} was answered", "أُجيب عن سؤالك حول {{document.title}}",
            "Hello {{user.first_name}},\n\n{{actor.name}} answered your question about **{{document.title}}** ({{document.id}}). Open My questions to read the answer.",
            "مرحبًا {{user.first_name}}،\n\nأجاب {{actor.name}} عن سؤالك حول **{{document.title}}** ({{document.id}}). افتح أسئلتي لقراءة الإجابة."),
        ["report.delivered"] = ("Your report: {{report.name}}", "تقريرك: {{report.name}}",
            "Hello {{user.first_name}},\n\nYour scheduled report **{{report.name}}** for {{period}} is ready. It covers only the data you are allowed to see.",
            "مرحبًا {{user.first_name}}،\n\nتقريرك المجدول **{{report.name}}** عن {{period}} جاهز، ويشمل البيانات المسموح لك بالاطلاع عليها فقط."),
        ["report.export_ready"] = ("Your export is ready: {{report.name}}", "التصدير جاهز: {{report.name}}",
            "Hello {{user.first_name}},\n\nThe export **{{report.name}}** you asked for is ready to download for 7 days.",
            "مرحبًا {{user.first_name}}،\n\nالتصدير **{{report.name}}** الذي طلبته جاهز للتنزيل لمدة 7 أيام."),
        ["report.attention_reminder"] = ("{{count}} of your documents need attention", "{{count}} من وثائقك تحتاج إلى متابعة",
            "Hello {{user.first_name}},\n\n{{count}} of the documents you own have an overdue review, low acknowledgment or an outdated translation. Open EPMS to see them.",
            "مرحبًا {{user.first_name}}،\n\n{{count}} من الوثائق التي تملكها عليها مراجعة متأخرة أو نسبة إقرار منخفضة أو ترجمة غير محدّثة. افتح EPMS للاطلاع عليها."),
        ["owner.transferred"] = ("You now own {{document.title}}", "أصبحت مالك {{document.title}}",
            "Hello {{user.first_name}},\n\nOwnership of **{{document.title}}** ({{document.id}}) moved to you from {{previous_owner.name}}.",
            "مرحبًا {{user.first_name}}،\n\nانتقلت ملكية **{{document.title}}** ({{document.id}}) إليك من {{previous_owner.name}}."),
    };

    public static TemplateText For(string eventKey, string channel)
    {
        var t = Texts.TryGetValue(eventKey, out var x) ? x : ("{{tenant.name}}: " + eventKey, "{{tenant.name}}: " + eventKey, "", "");
        return channel == NotificationChannels.Email
            ? new TemplateText(t.Item1, t.Item2, t.Item3, t.Item4)
            : new TemplateText(t.Item1, t.Item2, "", "");
    }

    public static bool Has(string eventKey) => Texts.ContainsKey(eventKey);

    /// <summary>Channels with an editable template (in-app is the title only).</summary>
    public static readonly string[] Channels = [NotificationChannels.Email, NotificationChannels.InApp];
}
