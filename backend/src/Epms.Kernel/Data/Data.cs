using System.Data.Common;
using Epms.Kernel.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Epms.Kernel.Data;

/// <summary>Implemented by every tenant-owned entity. The tenant id is stamped on insert and filtered on read.</summary>
public interface ITenantOwned
{
    Guid TenantId { get; set; }
}

/// <summary>
/// Opens a separate connection bound to the current tenant, outside the request's unit of work. For writes that must
/// commit on their own even if the caller's transaction rolls back (e.g. never-reused document numbers, BR-15).
/// </summary>
public sealed class TenantConnections(AppDataSource source, ITenantContext tenant)
{
    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct = default)
    {
        var conn = source.DataSource.CreateConnection();
        await conn.OpenAsync(ct);
        await DbSession.ApplyTenantAsync(conn, tenant, ct);
        return conn;
    }
}

/// <summary>App-role data source (no BYPASSRLS, no DDL).</summary>
public sealed class AppDataSource(NpgsqlDataSource dataSource)
{
    public NpgsqlDataSource DataSource { get; } = dataSource;
}

/// <summary>
/// One Postgres connection per scope, shared by every module DbContext so a unit of work is one transaction.
/// Every open binds app.tenant_id (empty when no tenant → RLS returns nothing: fail closed).
/// </summary>
public sealed class DbSession(AppDataSource source, ITenantContext tenant) : IAsyncDisposable
{
    private readonly List<DbContext> _contexts = [];
    private NpgsqlConnection? _connection;

    public NpgsqlConnection Connection => _connection ??= source.DataSource.CreateConnection();
    public NpgsqlTransaction? Transaction { get; private set; }
    public IReadOnlyList<DbContext> Contexts => _contexts;

    internal ITenantContext Tenant => tenant;

    public async Task<NpgsqlConnection> OpenAsync(CancellationToken ct = default)
    {
        if (Connection.State != System.Data.ConnectionState.Open)
        {
            await Connection.OpenAsync(ct);
            await ApplyTenantAsync(Connection, tenant, ct);
        }
        return Connection;
    }

    internal static async Task ApplyTenantAsync(DbConnection connection, ITenantContext tenant, CancellationToken ct)
    {
        await using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.tenant_id', @t, false)";
        var p = cmd.CreateParameter();
        p.ParameterName = "t";
        p.Value = tenant.HasTenant ? tenant.TenantId.ToString() : "";
        cmd.Parameters.Add(p);
        await cmd.ExecuteScalarAsync(ct);
    }

    internal static void ApplyTenant(DbConnection connection, ITenantContext tenant)
    {
        using var cmd = connection.CreateCommand();
        cmd.CommandText = "SELECT set_config('app.tenant_id', @t, false)";
        var p = cmd.CreateParameter();
        p.ParameterName = "t";
        p.Value = tenant.HasTenant ? tenant.TenantId.ToString() : "";
        cmd.Parameters.Add(p);
        cmd.ExecuteScalar();
    }

    internal void Register(DbContext ctx)
    {
        _contexts.Add(ctx);
        if (Transaction is not null) ctx.Database.UseTransaction(Transaction);
    }

    internal async Task<NpgsqlTransaction> BeginAsync(CancellationToken ct)
    {
        var conn = await OpenAsync(ct);
        Transaction = await conn.BeginTransactionAsync(ct);
        foreach (var c in _contexts) await c.Database.UseTransactionAsync(Transaction, ct);
        return Transaction;
    }

    internal async Task EndAsync()
    {
        foreach (var c in _contexts)
        {
            await c.Database.UseTransactionAsync(null);
            c.ChangeTracker.Clear();
        }
        if (Transaction is not null) await Transaction.DisposeAsync();
        Transaction = null;
    }

    public async ValueTask DisposeAsync()
    {
        if (Transaction is not null) await Transaction.DisposeAsync();
        if (_connection is not null) await _connection.DisposeAsync();
    }
}

/// <summary>Binds app.tenant_id whenever EF opens the shared connection itself.</summary>
internal sealed class TenantConnectionInterceptor(ITenantContext tenant) : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) =>
        DbSession.ApplyTenant(connection, tenant);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken ct = default) =>
        DbSession.ApplyTenantAsync(connection, tenant, ct);
}

/// <summary>
/// Base for every module DbContext: own schema, snake_case, tenant global filter (defence in depth on top of RLS),
/// tenant id stamped on insert, shared connection/transaction.
/// </summary>
public abstract class ModuleDbContext : DbContext
{
    private readonly ITenantContext _tenant;

    protected ModuleDbContext(DbContextOptions options, DbSession session) : base(options)
    {
        _tenant = session.Tenant;
        session.Register(this);
    }

    /// <summary>The Postgres schema this module owns (SDC-02).</summary>
    protected abstract string Schema { get; }

    /// <summary>Used by the global query filter. Evaluated per query.</summary>
    protected Guid? CurrentTenantId => _tenant.HasTenant ? _tenant.TenantId : null;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.HasDefaultSchema(Schema);
        ConfigureModel(modelBuilder);
        foreach (var et in modelBuilder.Model.GetEntityTypes())
        {
            if (!typeof(ITenantOwned).IsAssignableFrom(et.ClrType)) continue;
            var method = typeof(ModuleDbContext).GetMethod(nameof(ApplyTenantFilter),
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!
                .MakeGenericMethod(et.ClrType);
            method.Invoke(this, [modelBuilder]);
        }
    }

    protected abstract void ConfigureModel(ModelBuilder modelBuilder);

    private void ApplyTenantFilter<T>(ModelBuilder mb) where T : class, ITenantOwned =>
        mb.Entity<T>().HasQueryFilter(e => CurrentTenantId != null && e.TenantId == CurrentTenantId);

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken ct = default)
    {
        StampTenant();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, ct);
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        StampTenant();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    private void StampTenant()
    {
        foreach (var entry in ChangeTracker.Entries<ITenantOwned>())
        {
            if (entry.State == EntityState.Added)
                entry.Entity.TenantId = _tenant.TenantId; // throws when no tenant: fail closed
            else if (entry.State is EntityState.Modified or EntityState.Deleted && entry.Entity.TenantId != _tenant.TenantId)
                throw new InvalidOperationException("Cross-tenant write blocked.");
        }
    }
}

public static class ModuleDbContextOptions
{
    /// <summary>Configures a module DbContext on the shared scoped connection.</summary>
    public static void Configure(DbContextOptionsBuilder options, IServiceProvider sp)
    {
        var session = (DbSession)sp.GetService(typeof(DbSession))!;
        var tenant = (ITenantContext)sp.GetService(typeof(ITenantContext))!;
        options.UseNpgsql(session.Connection, o => o.UseQuerySplittingBehavior(QuerySplittingBehavior.SingleQuery))
            .UseSnakeCaseNamingConvention()
            .AddInterceptors(new TenantConnectionInterceptor(tenant));
    }
}

/// <summary>Runs work in one transaction across all module contexts, flushing audit and outbox before commit.</summary>
public interface IUnitOfWork
{
    Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default);
    Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default);
    bool InTransaction { get; }

    /// <summary>
    /// Inside a transaction, writes every module's pending changes now (still uncommitted), so a later read in the same transaction sees them,
    /// e.g. through another module's query service. Outside a transaction it does nothing.
    /// </summary>
    Task FlushAsync(CancellationToken ct);

    /// <summary>
    /// Runs <paramref name="action"/> once the outermost transaction commits (dropped on rollback), or now when no transaction is open.
    /// Use it for side effects outside the database, such as enqueuing a job that reads the rows just written.
    /// </summary>
    void AfterCommit(Action action);
}

/// <summary>Hooks that run inside the transaction just before commit (audit chain, outbox).</summary>
public interface IPreCommitHook
{
    int Order { get; }
    Task BeforeCommitAsync(NpgsqlConnection connection, NpgsqlTransaction tx, CancellationToken ct);
}

internal sealed class UnitOfWork(DbSession session, IEnumerable<IPreCommitHook> hooks) : IUnitOfWork
{
    private readonly List<Action> _afterCommit = [];

    public bool InTransaction => session.Transaction is not null;

    public void AfterCommit(Action action)
    {
        if (InTransaction) _afterCommit.Add(action);
        else action();
    }

    public async Task ExecuteAsync(Func<CancellationToken, Task> work, CancellationToken ct = default) =>
        await ExecuteAsync<bool>(async c => { await work(c); return true; }, ct);

    public async Task FlushAsync(CancellationToken ct)
    {
        if (!InTransaction) return;
        foreach (var ctx in session.Contexts.Where(c => c.ChangeTracker.HasChanges()).ToList())
            await ctx.SaveChangesAsync(ct);
    }

    public async Task<T> ExecuteAsync<T>(Func<CancellationToken, Task<T>> work, CancellationToken ct = default)
    {
        if (InTransaction) return await work(ct); // nested: join the outer transaction

        var tx = await session.BeginAsync(ct);
        T result;
        try
        {
            result = await work(ct);
            foreach (var ctx in session.Contexts.Where(c => c.ChangeTracker.HasChanges()).ToList())
                await ctx.SaveChangesAsync(ct);
            foreach (var hook in hooks.OrderBy(h => h.Order))
                await hook.BeforeCommitAsync(session.Connection, tx, ct);
            await tx.CommitAsync(ct);
        }
        catch
        {
            _afterCommit.Clear();
            await tx.RollbackAsync(CancellationToken.None);
            foreach (var hook in hooks.OfType<IRollbackAware>()) hook.OnRollback();
            throw;
        }
        finally
        {
            await session.EndAsync();
        }

        // Committed: run the deferred side effects (outside the try, so a failure here never rolls back committed work).
        var pending = _afterCommit.ToList();
        _afterCommit.Clear();
        foreach (var action in pending) action();
        return result;
    }
}

public interface IRollbackAware
{
    void OnRollback();
}
