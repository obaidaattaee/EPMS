# 14 — Module Contracts Registry

Status: **binding**, 4 Dec 2026. This is the single source of truth for the names of the cross-module interfaces (in each module's `Contracts/` folder) and integration events. Every prompt in [`/prompts`](../prompts) must use exactly these names. If a module needs something that isn't listed here, add it **here first** under its owning module, then use it.

Rules:
- Only the **owner** defines an interface or publishes an event. Every other module consumes it.
- Events are named `<Prefix>.<Entity><PastTense>`. They carry IDs plus minimal fields, never document content (doc 12 §3.6).
- An "extension point" interface is defined by the owner and **implemented** by other modules, for example the My Tasks feed sources.

## 1. Interfaces (`Contracts/`)

| Owner | Interface | Purpose | Main consumers |
|---|---|---|---|
| **M00** Kernel | `ITenantContext`, `IPermissionService`, `IAuditWriter`, `IAuditChainVerifier`, `IOutbox`, `IIntegrationEventHandler<T>`, `IJobScheduler`, `IFileService`, `ISearchIndexer`, `ISearchQuery`, `IFeatureFlags`, `IClock`, `ICalendar`, `INotifier`, `IAiGateway` | Platform services (doc 12 §3.2) | All |
| | `IImportPipeline` | Generic import: template, upload xlsx/csv, mapping, validation, dry run, chunked commit, error file | All importers |
| | `IImporter` *(extension point)* | Each data-owning module registers importers (users M01; org/taxonomy M02; documents M03; offline attestations M10; exceptions M14; frameworks M15) | M01, M02, M03, M10, M14, M15 |
| **M01** IAM | `ICurrentUser` | Current user, roles and scopes | All |
| | `IUserDirectory` | Users, users by role, role members, manager chain | M07, M08, M09, M10, M13, M17, M19 |
| | `IPermissionCatalogue` | Registry where modules declare their permissions | All |
| | `IScopeEvaluator` | Own / Asg / Team / Aud scope checks | All |
| | `ISeparationOfDuties` | SoD checks (BR-02, BR-09), honouring the tenant policy `sod.blockSelfApproval` (default on) | M08, M14 |
| | `IUserProvisioning` | Create, update, deactivate users (called by SCIM and HR sync in M20) | M20 |
| **M02** Organization | `IOrgDirectory` | Org units, unit heads, locations, job titles, **groups** | M08, M09, M10, M13, M17 |
| | `IOrgDirectoryWriter` | Org changes from HR sync | M20 |
| | `IDocumentTypeCatalogue` | Document types and their rules | M03, M04, M05, M06, M08, M09, M10, M13, M14 |
| | `IMetadataSchema`, `ITaxonomy`, `IDocumentCodeGenerator`, `IReminderPolicy`, `IBranding` | Configuration reads | M03, M04, M07, M10, M13, M14 |
| | `ITenantCalendar` | Working days, holidays, Hijri (implements the kernel `ICalendar` working-day part) | All schedulers |
| **M03** Library | `IDocumentCatalogue` | Read documents and metadata, permission-filtered | M04–M22 |
| | `IDocumentCommands`, `IDocumentLifecycle` | Create and update documents, status transitions | M04, M05, M09, M13 |
| | `IDocumentVisibility` | "Can user X see document Y" (classification, BR-11) | M07, M12, M17, M22 |
| | `IDocumentIndexer` | Re-index requests | M04, M06, M15 |
| | `IApplicabilityRule` *(extension point)* | "Applicable to me". Default rule in M03, replaced by M09's audience rule. | M09, M12 |
| **M04** Authoring | `IContentStore` | Draft content and draft clauses | M05, M06 |
| | `IContentCommands`, `IAttachmentReader`, `IExportService` | Content editing, attachments, PDF/DOCX export | M05, M10, M18 |
| | `ITemplateCatalog` | Document templates and mandatory sections | M22 |
| **M05** Versions | `IVersionQueries` | Read versions, version status, change class, hash | M06–M22 |
| | `IVersionCommands` | Start revision, restore, set change info | M04, M13 |
| | `IVersionLifecycle` | Submit, approve, return, **mark published/superseded/retired** (called by M08 and M09) | M08, M09, M13 |
| | `IVersionDiff` | Clause-level compare | M08, M22 |
| | `IClauseReader` | Clauses of any version by `stable_key` (published versions are immutable) | M06, M11, M12, M14, M15, M22 |
| | `IPublishedContentProvider` | Current published content for reading and search | M03, M10, M12, M22 |
| **M06** Bilingual | `ITranslationStatus` | Per-language status and out-of-date clauses | M08, M09, M10, M11, M12 |
| | `IReaderLanguage` | Which language a user reads, with fallback (LOC-05) | M10, M12 |
| | `ILocalizationGate` | Publish rule check (LOC-04) | M09 |
| | `ITranslationCommands` | Mark current, confirm clause | M22 |
| **M07** Notifications | `INotifier` (implementation), `IDeepLinkBuilder` | Send notifications, build deep links | All |
| | `INotificationChannel` *(extension point)* | Channels: email, in-app (M07); Teams, Slack (M20); push (M21) | M20, M21 |
| **M08** Workflow | `IApprovalEngine` | Start, decide and cancel approval instances. **Generic**: used for versions and exceptions. | M05, M14 |
| | `IApprovalReader` | Instance and task state, tracker | M05, M12, M17 |
| | `IApprovalInboxSource` *(extension point)* | Extra inbox tabs, for example Exceptions | M14 |
| **M09** Publishing | `IPublishing` | Publish, schedule, withdraw, **retire**, undo retire | M13, M14 |
| | `IPublicationReader` | Publications, audience rule, attestation settings | M10, M12, M17 |
| | `IAudienceResolver` | Evaluate an audience rule to users and counts | M10, M12, M17 |
| **M10** Attestation | `IAttestationReader` | Attestations **and campaigns**: status, rates, per user and unit | M12, M15, M17, M18 |
| | `IAttestationEvidence` | Evidence export rows | M18 |
| **M11** Training | `IQuizGate` | "Has user X passed the quiz for version V" | M10 |
| | `IFaqWriter`, `IQuizDraftSink`, `ILearningDraftSink` | FAQ promotion, AI draft hand-in | M12, M22 |
| **M12** Portal | `ITaskSource` *(extension point)* | Each module feeds My Tasks | M08, M10, M13, M14 |
| **M13** Review | `IReviewQuery` | Review dates, overdue, outcomes | M15, M17 |
| | `IRetentionService` | Archive, purge, legal hold checks | M18, M19, M23 |
| **M14** Exceptions | `IExceptionQuery`, `IExceptionService` | Exception register reads; create from API | M15, M17, M20 |
| **M15** Frameworks | `IFrameworkQuery`, `IControlQuery`, `IMappingQuery`, `ICoverageQuery`, `IControlEvidenceProvider`, `IMappingSuggestionSink` | Frameworks, controls, mappings, coverage | M03, M12, M17, M18, M22 |
| **M16** Violations | `IViolationStats`, `ICaseExportService`, `IMyReportsQuery` | Trends; ITSM push; reporter's own reports | M12, M17, M20 |
| **M17** Reporting | `IReportQuery`, `IReportDataset`, `IExportRenderer` | Report data and rendering | M18, M20 |
| **M18** Audit | `IAuditQuery`, `IAuditExportCursor`, `IElevatedAccessService`, `IEvidencePackService` | Audit search/export, IAM-06, evidence packs | M19, M20, M23 |
| | `IEvidenceSectionProvider` *(extension point)* | Modules add sections to evidence packs | M10, M14, M15 |
| **M19** Tenancy | `ITenantDirectory`, `IPlanEntitlements`, `IOperatorAccessGrant` | Tenants, plans/quotas, TEN-09 grants | M00 kernel, M18, M20 |
| | `IExportContributor` *(extension point)* | Modules add data to the tenant export (TEN-08) | All data-owning modules |
| **M20** Integrations | `IApiScopeRegistry`, `IHrSyncStatus` | OAuth scopes, HR sync status | M01, M02 |
| | `IDirectoryConnector` *(extension point)* | Directory sources for user/org import and scheduled sync: LDAP/Active Directory, Microsoft Entra ID, Okta, Google Workspace | M01 (user import wizard) |
| **M22** AI | `IAiSuggestions`, `IAiAcceptance`, `IAiUsage` | Suggestions, human acceptance (BR-20), metering | M04, M05, M06, M11, M15, M19 |
| **M23** Release | `IDataSubjectService`, `IDsrContributor` *(extension point)* | PDPL/GDPR requests | All data-owning modules |

## 2. Integration events

| Owner | Events |
|---|---|
| **M00** | `Kernel.FileScanned`, `Kernel.FileRejected`, `Kernel.ImportCompleted` |
| **M01** | `Iam.UserProvisioned` (also joiners), `Iam.UserUpdated`, `Iam.UserDeactivated` (leavers and deprovisioning), `Iam.UserReactivated`, `Iam.RolesChanged`, `Iam.SessionStarted`, `Iam.SessionRevoked`, `Iam.SecurityPolicyChanged` |
| **M02** | `Adm.OrgUnitChanged`, `Adm.OrgMembershipChanged` (**movers**: unit, manager, job title, location), `Adm.DocumentTypeChanged`, `Adm.MetadataSchemaChanged`, `Adm.TaxonomyChanged`, `Adm.CalendarChanged`, `Adm.ReminderPolicyChanged`, `Adm.BrandingChanged`, `Adm.ConfigVersionCreated` |
| **M03** | `Lib.DocumentCreated`, `Lib.DocumentMetadataChanged`, `Lib.DocumentOwnerChanged`, `Lib.DocumentRelationChanged`, `Lib.DocumentStatusChanged`, `Lib.DocumentDeleted`, `Lib.ImportCompleted` |
| **M04** | `Aut.DraftCreated`, `Aut.ContentSaved` (records editors for SoD), `Aut.ClauseStructureChanged`, `Aut.AttachmentAdded`, `Aut.AttachmentRemoved`, `Aut.CommentAdded`, `Aut.MentionRaised`, `Aut.ExportReady` |
| **M05** | `Ver.VersionCreated`, `Ver.ChangeInfoSet`, `Ver.VersionSubmitted`, `Ver.VersionReturned`, `Ver.VersionApproved`, `Ver.VersionRestored` |
| **M06** | `Loc.TranslationStarted`, `Loc.ClausesFlagged`, `Loc.ClauseResolved`, `Loc.TranslationMarkedCurrent`, `Loc.TranslationStatusChanged` |
| **M07** | `Ntf.Delivered`, `Ntf.Bounced`, `Ntf.Failed` |
| **M08** | `Wf.InstanceStarted`, `Wf.TaskAssigned`, `Wf.TaskDecided`, `Wf.TaskEscalated`, `Wf.InfoRequested`, `Wf.InstanceApproved`, `Wf.InstanceRejected`, `Wf.InstanceReturned`, `Wf.InstanceCancelled`, `Wf.TemplateChanged` |
| **M09** | **`Pub.VersionPublished`** (the only "published" event), `Pub.VersionSuperseded`, `Pub.PublicationScheduled`, `Pub.DocumentWithdrawn`, `Pub.DocumentRetired`, `Pub.RetireUndone`, `Pub.AudienceMembershipChanged` |
| **M10** | `Att.Assigned`, `Att.Opened`, `Att.ReadProofMet`, `Att.Completed`, `Att.Declined`, `Att.Overdue`, `Att.Escalated`, `Att.Cancelled`, `Att.OfflineRecorded`, `Att.DisciplinaryThresholdReached` |
| **M11** | `Trn.QuizAttempted`, `Trn.QuizPassed`, `Trn.QuizFailedFinal`, `Trn.LmsCompletionRecorded` |
| **M12** | `Prt.QuestionAsked`, `Prt.QuestionAnswered`, `Prt.QuestionPromoted` |
| **M13** | `Rev.ReviewDue`, `Rev.ReviewEscalated`, `Rev.ReviewCompleted`, `Rev.OwnershipTransferred`, `Rev.VersionArchived`, `Rev.VersionPurged` |
| **M14** | `Exc.Submitted`, `Exc.Approved`, `Exc.Rejected`, `Exc.Expiring`, `Exc.Expired`, `Exc.RenewalRequested`, `Exc.Closed`, `Exc.Revoked` |
| **M15** | `Cmp.FrameworkCreated`, `Cmp.FrameworkImported`, `Cmp.FrameworkActivated`, `Cmp.MappingAdded`, `Cmp.MappingRemoved`, `Cmp.CoverageChanged` |
| **M16** | `Vio.CaseCreated`, `Vio.CaseStatusChanged`, `Vio.CaseClosed`, `Vio.ReporterMessage` |
| **M17** | `Rpt.ScheduledReportDelivered` |
| **M18** | `Aud.Anchored`, `Aud.ChainVerified`, `Aud.ChainBroken`, `Aud.ElevatedAccessRequested`, `Aud.ElevatedAccessGranted`, `Aud.EvidencePackReady` |
| **M19** | `Ten.TenantCreated`, `Ten.TenantSuspended`, `Ten.TenantReactivated`, `Ten.TenantTerminationStarted`, `Ten.TenantPurged`, `Ten.PlanChanged`, `Ten.FeatureFlagChanged`, `Ten.QuotaThresholdReached`, `Ten.OperatorAccessRequested`, `Ten.OperatorAccessGranted`, `Ten.OperatorAccessRevoked` |
| **M20** | `Int.HrSyncCompleted`, `Int.DirectorySyncCompleted`, `Int.LmsCompletionReceived`, `Int.ExternalTicketUpdated`. *HR joiners, movers and leavers are **not** separate events: M20 calls `IUserProvisioning` / `IOrgDirectoryWriter`, which publish the `Iam.*` and `Adm.*` events above.* |
| **M21** | `Mob.DeviceRegistered`, `Mob.DeviceRevoked`. *Push is an `INotificationChannel` implementation, not an event consumer.* |
| **M22** | `Ai.InteractionLogged` (every Q&A and suggestion), `Ai.LowConfidenceQuestion`, `Ai.SuggestionAccepted`, `Ai.SuggestionRejected`, `Ai.UsageUpdated`, `Ai.SettingsChanged` |

## 3. Renamed names (old → canonical)
Earlier prompt drafts used these names. They are replaced everywhere.

| Old | Canonical |
|---|---|
| `IDocumentReader`, `ILibraryQuery` | `IDocumentCatalogue` |
| `IVersionReader` | `IVersionQueries` |
| `IVersionService` | `IVersionCommands` |
| `IClauseQuery` | `IClauseReader` |
| `ITranslationReader` | `ITranslationStatus` |
| `IWorkflowEngine` | `IApprovalEngine` |
| `IPublishingService` | `IPublishing` |
| `IAttestationQuery`, `ICampaignQuery` | `IAttestationReader` |
| `IMappingReader` | `IMappingQuery` |
| `IAuditReader` | `IAuditQuery` |
| `IGroupDirectory` | `IOrgDirectory` |
| `IRoleDirectory` | `IUserDirectory` |
| `Ver.VersionPublished` | `Pub.VersionPublished` |
| `Ver.VersionSuperseded` | `Pub.VersionSuperseded` |
| `Ver.VersionRetired` | `Pub.DocumentRetired` |
| `Ver.VersionEdited` | `Aut.ContentSaved` |
| `Iam.UserDeprovisioned`, `Adm.UserLeft`, `Int.HrLeaver` | `Iam.UserDeactivated` |
| `Iam.UserMoved`, `Adm.UserMoved`, `Int.HrMover` | `Adm.OrgMembershipChanged` |
| `Int.HrJoiner` | `Iam.UserProvisioned` |
| `Org.UnitChanged` | `Adm.OrgUnitChanged` |
| `Pub.RetirementUndone` | `Pub.RetireUndone` |
| `Pub.AudienceChanged` | `Pub.AudienceMembershipChanged` |
| `Loc.TranslationPublished` | `Pub.VersionPublished` |
| `Wf.SubmissionAccepted` | `Wf.InstanceStarted` |
| `Wf.InstanceCompleted` | `Wf.InstanceApproved` / `Wf.InstanceRejected` / `Wf.InstanceCancelled` |
| `Cmp.MappingChanged` | `Cmp.MappingAdded` + `Cmp.MappingRemoved` |
| `Ai.QuestionAnswered` | `Ai.InteractionLogged` |
| `Kernel.SessionStarted` | `Iam.SessionStarted` |
| `Ntf.NotificationCreated` (for push) | M21 implements `INotificationChannel` |
