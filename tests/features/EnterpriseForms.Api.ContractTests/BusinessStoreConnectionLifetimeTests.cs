using System.Data;
using System.Data.Common;
using EnterpriseForms.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Xunit;

namespace EnterpriseForms.Api.ContractTests;

/// <summary>
/// PX-C14-1: the business API kept business-database connections that were never returned to the pool (idle, last statement
/// <c>ROLLBACK</c>) until PostgreSQL refused connections (53300). Cause: <see cref="BusinessStore.BeginScopeAsync"/> let EF Core open the
/// connection and then failed (an already cancelled request token is checked by Npgsql only after a pooled connection is rented) before any
/// caller owned the context, so nothing ever disposed it. These tests stand in for the database with EF Core interceptors: the connection
/// "opens" without a server, and the test observes whether EF Core disposes it. The live-stack reproduction is in the PX-C14-1 record.
/// </summary>
public sealed class BusinessStoreConnectionLifetimeTests
{
    [Fact]
    public async Task ScopeFailingAfterTheConnectionOpenedStillReturnsTheConnection()
    {
        var database = new FakeDatabase();
        var store = new BusinessStore(database.Factory, TimeProvider.System);
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.BeginScopeAsync(cancelled.Token));

        Assert.Equal(1, database.Opened);
        Assert.Equal(1, database.Disposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task ScopeFailingForAnotherReasonAfterOpenStillReturnsTheConnection()
    {
        var database = new FakeDatabase { BeginFailure = new InvalidOperationException("begin failed") };
        var store = new BusinessStore(database.Factory, TimeProvider.System);

        await Assert.ThrowsAsync<InvalidOperationException>(() => store.BeginScopeAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, database.Opened);
        Assert.Equal(1, database.Disposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task DisposedUncommittedScopeRollsBackAndReturnsTheConnection()
    {
        var database = new FakeDatabase();
        var store = new BusinessStore(database.Factory, TimeProvider.System);

        var scope = await store.BeginScopeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(0, database.Disposed);
        await scope.DisposeAsync();

        Assert.Equal(1, database.RolledBack);
        Assert.Equal(1, database.Disposed);
        Assert.True(database.AllContextsDisposed);
    }

    /// <summary>Phase C14b review M-2: the catalogue unit of work returns its connection even when the rollback throws.</summary>
    [Fact]
    public async Task CatalogueScopeRollbackFailurePropagatesButStillReturnsTheConnection()
    {
        var database = new FakeDatabase { RollbackFailure = new IOException("connection broken") };
        var store = new EnterpriseForms.Infrastructure.Features.Organizations.OrganizationCatalogueStore(database.Factory);

        var scope = await store.BeginScopeAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(async () => await scope.DisposeAsync());

        Assert.Equal(1, database.Disposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task DisposedUncommittedCatalogueScopeRollsBackAndReturnsTheConnection()
    {
        var database = new FakeDatabase();
        var store = new EnterpriseForms.Infrastructure.Features.Organizations.OrganizationCatalogueStore(database.Factory);

        var scope = await store.BeginScopeAsync(TestContext.Current.CancellationToken);
        await scope.DisposeAsync();

        Assert.Equal(1, database.RolledBack);
        Assert.Equal(1, database.Disposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task RollbackFailurePropagatesButStillReturnsTheConnection()
    {
        var database = new FakeDatabase { RollbackFailure = new IOException("connection broken") };
        var store = new BusinessStore(database.Factory, TimeProvider.System);

        var scope = await store.BeginScopeAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(async () => await scope.DisposeAsync());

        Assert.Equal(1, database.Disposed);
        Assert.True(database.AllContextsDisposed);
    }

    /// <summary>An EF Core business context whose connection opens, begins, rolls back and is disposed without a server.</summary>
    private sealed class FakeDatabase : DbConnectionInterceptor, IDbTransactionInterceptor
    {
        private readonly List<BusinessDbContext> contexts = [];

        public FakeDatabase() => Factory = new ContextFactory(this);

        public IDbContextFactory<BusinessDbContext> Factory { get; }

        public Exception? BeginFailure { get; init; }

        public Exception? RollbackFailure { get; init; }

        public int Opened { get; private set; }

        public int Disposed { get; private set; }

        public int RolledBack { get; private set; }

        public bool AllContextsDisposed => contexts.All(IsDisposed);

        private static bool IsDisposed(BusinessDbContext context)
        {
            try
            {
                _ = context.Model;
                return false;
            }
            catch (ObjectDisposedException)
            {
                return true;
            }
        }

        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            // As Npgsql's pool does for an idle connection: the rent succeeds without looking at the token.
            Opened++;
            return ValueTask.FromResult(InterceptionResult.Suppress());
        }

        public override InterceptionResult ConnectionOpening(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Opened++;
            return InterceptionResult.Suppress();
        }

        public override ValueTask<InterceptionResult> ConnectionDisposingAsync(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Disposed++;
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult ConnectionDisposing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            Disposed++;
            return result;
        }

        public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            // As Npgsql's BeginTransaction does: the token is checked after the connection is open.
            cancellationToken.ThrowIfCancellationRequested();
            if (BeginFailure is not null)
            {
                throw BeginFailure;
            }

            return ValueTask.FromResult(InterceptionResult<DbTransaction>.SuppressWithResult(new FakeTransaction(connection)));
        }

        public ValueTask<InterceptionResult> TransactionRollingBackAsync(DbTransaction transaction, TransactionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default)
        {
            RolledBack++;
            if (RollbackFailure is not null)
            {
                throw RollbackFailure;
            }

            return ValueTask.FromResult(InterceptionResult.Suppress());
        }

        private sealed class ContextFactory(FakeDatabase database) : IDbContextFactory<BusinessDbContext>
        {
            public BusinessDbContext CreateDbContext()
            {
                var options = new DbContextOptionsBuilder<BusinessDbContext>()
                    .UseNpgsql("Host=unused.invalid;Database=unused;Username=unused;Password=unused")
                    .AddInterceptors(database)
                    .Options;
                var context = new BusinessDbContext(options);
                database.contexts.Add(context);
                return context;
            }
        }

        private sealed class FakeTransaction(DbConnection connection) : DbTransaction
        {
            public override IsolationLevel IsolationLevel => IsolationLevel.ReadCommitted;

            protected override DbConnection DbConnection => connection;

            public override void Commit()
            {
            }

            public override void Rollback()
            {
            }
        }
    }
}
