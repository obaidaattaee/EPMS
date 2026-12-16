using Epms.Kernel.Data;
using Epms.Modules.Int.Domain;
using Microsoft.EntityFrameworkCore;

namespace Epms.Modules.Int.Infrastructure;

public sealed class IntDbContext(DbContextOptions<IntDbContext> options, DbSession session) : ModuleDbContext(options, session)
{
    protected override string Schema => "int";

    public DbSet<Connector> Connectors => Set<Connector>();
    public DbSet<ProxySetting> Proxy => Set<ProxySetting>();
    public DbSet<ApiClient> ApiClients => Set<ApiClient>();
    public DbSet<ApiClientUsage> ApiUsage => Set<ApiClientUsage>();
    public DbSet<WebhookSubscription> Webhooks => Set<WebhookSubscription>();
    public DbSet<WebhookDelivery> Deliveries => Set<WebhookDelivery>();
    public DbSet<WebhookAttempt> Attempts => Set<WebhookAttempt>();
    public DbSet<ScimToken> ScimTokens => Set<ScimToken>();
    public DbSet<ScimUser> ScimUsers => Set<ScimUser>();
    public DbSet<ScimGroup> ScimGroups => Set<ScimGroup>();
    public DbSet<HrSource> HrSources => Set<HrSource>();
    public DbSet<HrSyncRun> HrRuns => Set<HrSyncRun>();
    public DbSet<HrSyncItem> HrItems => Set<HrSyncItem>();
    public DbSet<HrSnapshot> HrSnapshots => Set<HrSnapshot>();
    public DbSet<DirectoryConnectorRow> Directories => Set<DirectoryConnectorRow>();
    public DbSet<DirectoryRun> DirectoryRuns => Set<DirectoryRun>();
    public DbSet<DirectoryMember> DirectoryMembers => Set<DirectoryMember>();
    public DbSet<DirectoryGroupOwner> DirectoryGroups => Set<DirectoryGroupOwner>();
    public DbSet<ChatLink> ChatLinks => Set<ChatLink>();
    public DbSet<ChatMessage> ChatMessages => Set<ChatMessage>();
    public DbSet<ExternalTicket> Tickets => Set<ExternalTicket>();
    public DbSet<LmsLink> LmsLinks => Set<LmsLink>();
    public DbSet<LtiKey> LtiKeys => Set<LtiKey>();
    public DbSet<FeedRun> FeedRuns => Set<FeedRun>();
    public DbSet<FeedCursor> FeedCursors => Set<FeedCursor>();

    protected override void ConfigureModel(ModelBuilder b)
    {
        b.Entity<Connector>(e => { e.ToTable("connector"); e.HasKey(x => x.Id); e.Property(x => x.Config).HasColumnType("jsonb"); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<ProxySetting>(e => { e.ToTable("proxy_setting"); e.HasKey(x => x.TenantId); });
        b.Entity<ApiClient>(e => { e.ToTable("api_client"); e.HasKey(x => x.Id); });
        b.Entity<ApiClientUsage>(e => { e.ToTable("api_client_usage"); e.HasKey(x => new { x.TenantId, x.ClientId, x.Day }); });
        b.Entity<WebhookSubscription>(e => { e.ToTable("webhook_subscription"); e.HasKey(x => x.Id); });
        b.Entity<WebhookDelivery>(e => { e.ToTable("webhook_delivery"); e.HasKey(x => x.Id); e.Property(x => x.Payload).HasColumnType("jsonb"); });
        b.Entity<WebhookAttempt>(e => { e.ToTable("webhook_attempt"); e.HasKey(x => x.Id); });
        b.Entity<ScimToken>(e => { e.ToTable("scim_token"); e.HasKey(x => x.Id); });
        b.Entity<ScimUser>(e => { e.ToTable("scim_user"); e.HasKey(x => new { x.TenantId, x.UserId }); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<ScimGroup>(e => { e.ToTable("scim_group"); e.HasKey(x => x.Id); e.Property(x => x.Version).IsConcurrencyToken(); });
        b.Entity<HrSource>(e =>
        {
            e.ToTable("hr_source"); e.HasKey(x => x.Id);
            e.Property(x => x.Mapping).HasColumnType("jsonb"); e.Property(x => x.Config).HasColumnType("jsonb");
        });
        b.Entity<HrSyncRun>(e => { e.ToTable("hr_sync_run"); e.HasKey(x => x.Id); });
        b.Entity<HrSyncItem>(e =>
        {
            e.ToTable("hr_sync_item"); e.HasKey(x => x.Id);
            e.Property(x => x.Record).HasColumnType("jsonb"); e.Property(x => x.Diff).HasColumnType("jsonb");
            e.Property(x => x.EffectParams).HasColumnType("jsonb"); e.Property(x => x.OverrideValues).HasColumnType("jsonb");
        });
        b.Entity<HrSnapshot>(e => { e.ToTable("hr_snapshot"); e.HasKey(x => new { x.TenantId, x.EmployeeNo }); e.Property(x => x.Record).HasColumnType("jsonb"); });
        b.Entity<DirectoryConnectorRow>(e =>
        {
            e.ToTable("directory_connector"); e.HasKey(x => x.Id);
            e.Property(x => x.Config).HasColumnType("jsonb"); e.Property(x => x.Mapping).HasColumnType("jsonb");
            e.Property(x => x.Rules).HasColumnType("jsonb"); e.Property(x => x.Schedule).HasColumnType("jsonb");
        });
        b.Entity<DirectoryRun>(e => { e.ToTable("directory_run"); e.HasKey(x => x.Id); e.Property(x => x.Details).HasColumnType("jsonb"); });
        b.Entity<DirectoryMember>(e => { e.ToTable("directory_member"); e.HasKey(x => new { x.TenantId, x.ConnectorId, x.ExternalId }); });
        b.Entity<DirectoryGroupOwner>(e => { e.ToTable("directory_group"); e.HasKey(x => new { x.TenantId, x.ConnectorId, x.GroupName }); });
        b.Entity<ChatLink>(e => { e.ToTable("chat_link"); e.HasKey(x => new { x.TenantId, x.Platform, x.ExternalUserId }); e.Property(x => x.ConversationRef).HasColumnType("jsonb"); });
        b.Entity<ChatMessage>(e => { e.ToTable("chat_message"); e.HasKey(x => x.Id); e.Property(x => x.ConversationRef).HasColumnType("jsonb"); });
        b.Entity<ExternalTicket>(e => { e.ToTable("external_ticket"); e.HasKey(x => x.Id); });
        b.Entity<LmsLink>(e => { e.ToTable("lms_link"); e.HasKey(x => new { x.TenantId, x.DocumentId }); });
        b.Entity<LtiKey>(e => { e.ToTable("lti_key"); e.HasKey(x => x.TenantId); e.Property(x => x.PublicJwk).HasColumnType("jsonb"); });
        b.Entity<FeedRun>(e => { e.ToTable("feed_run"); e.HasKey(x => x.Id); });
        b.Entity<FeedCursor>(e => { e.ToTable("feed_cursor"); e.HasKey(x => new { x.TenantId, x.Feed }); });
    }
}
