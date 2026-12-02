using System.Data;
using System.Data.Common;
using AuthorizationAuthority.Application.Features.Content;
using AuthorizationAuthority.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using Xunit;

namespace AuthorizationAuthority.Tests;

/// <summary>
/// PX-C14-1 (Authority side): <see cref="AuthorityStore.BeginScopeAsync"/> and <see cref="AuthorityStore.BeginReadOnlySnapshotScopeAsync"/>
/// let EF Core open the connection and then failed (an already cancelled request token is checked by Npgsql only after a pooled connection
/// is rented; <c>SET TRANSACTION READ ONLY</c> can fail after BEGIN) before any caller owned the context, so the connection, and in the
/// snapshot case an open transaction, was never released. EF Core interceptors stand in for the database: the connection "opens" without a
/// server and the test observes whether the transaction and the connection are disposed.
/// </summary>
public sealed class AuthorityStoreConnectionLifetimeTests
{
    [Fact]
    public async Task ScopeFailingAfterTheConnectionOpenedStillReturnsTheConnection()
    {
        var database = new FakeDatabase();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.Store().BeginScopeAsync(cancelled.Token));

        Assert.Equal(1, database.Opened);
        Assert.Equal(1, database.ConnectionsDisposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task SnapshotScopeFailingToBeginStillReturnsTheConnection()
    {
        var database = new FakeDatabase();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => database.Store().BeginReadOnlySnapshotScopeAsync(cancelled.Token));

        Assert.Equal(1, database.Opened);
        Assert.Equal(1, database.ConnectionsDisposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task SnapshotScopeFailingToSetReadOnlyEndsTheTransactionAndReturnsTheConnection()
    {
        var database = new FakeDatabase { CommandFailure = new InvalidOperationException("SET TRANSACTION READ ONLY failed") };

        await Assert.ThrowsAsync<InvalidOperationException>(() => database.Store().BeginReadOnlySnapshotScopeAsync(TestContext.Current.CancellationToken));

        Assert.Equal(1, database.Began);
        Assert.Equal(1, database.TransactionsDisposed); // no transaction is left open
        Assert.Equal(1, database.ConnectionsDisposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task DisposedUncommittedSnapshotScopeRollsBackAndReturnsTheConnection()
    {
        var database = new FakeDatabase();

        var scope = await database.Store().BeginReadOnlySnapshotScopeAsync(TestContext.Current.CancellationToken);
        Assert.Equal(1, database.Commands);
        Assert.Equal(0, database.ConnectionsDisposed);
        await scope.DisposeAsync();

        Assert.Equal(1, database.RolledBack);
        Assert.Equal(1, database.TransactionsDisposed);
        Assert.Equal(1, database.ConnectionsDisposed);
        Assert.True(database.AllContextsDisposed);
    }

    [Fact]
    public async Task RollbackFailurePropagatesButStillReturnsTheConnection()
    {
        var database = new FakeDatabase { RollbackFailure = new IOException("connection broken") };

        var scope = await database.Store().BeginScopeAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<IOException>(async () => await scope.DisposeAsync());

        Assert.Equal(1, database.TransactionsDisposed);
        Assert.Equal(1, database.ConnectionsDisposed);
        Assert.True(database.AllContextsDisposed);
    }

    /// <summary>An EF Core Authority context whose connection opens, begins, runs a command, rolls back and is disposed without a server.</summary>
    private sealed class FakeDatabase : DbConnectionInterceptor, IDbTransactionInterceptor, IDbCommandInterceptor
    {
        private readonly List<AuthorityDbContext> contexts = [];

        public Exception? CommandFailure { get; init; }

        public Exception? RollbackFailure { get; init; }

        public int Opened { get; private set; }

        public int Began { get; private set; }

        public int Commands { get; private set; }

        public int RolledBack { get; private set; }

        public int TransactionsDisposed { get; private set; }

        public int ConnectionsDisposed { get; private set; }

        public bool AllContextsDisposed => contexts.All(IsDisposed);

        public AuthorityStore Store() => new(new ContextFactory(this), ContentAcceptancePolicy.Resolve(null, null));

        private static bool IsDisposed(AuthorityDbContext context)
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
            ConnectionsDisposed++;
            return ValueTask.FromResult(result);
        }

        public override InterceptionResult ConnectionDisposing(DbConnection connection, ConnectionEventData eventData, InterceptionResult result)
        {
            ConnectionsDisposed++;
            return result;
        }

        public ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(DbConnection connection, TransactionStartingEventData eventData, InterceptionResult<DbTransaction> result, CancellationToken cancellationToken = default)
        {
            // As Npgsql's BeginTransaction does: the token is checked after the connection is open.
            cancellationToken.ThrowIfCancellationRequested();
            Began++;
            return ValueTask.FromResult(InterceptionResult<DbTransaction>.SuppressWithResult(new FakeTransaction(this, connection, eventData.IsolationLevel)));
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

        public InterceptionResult<DbCommand> CommandCreating(CommandCorrelatedEventData eventData, InterceptionResult<DbCommand> result) =>
            InterceptionResult<DbCommand>.SuppressWithResult(new FakeCommand(this));

        private sealed class ContextFactory(FakeDatabase database) : IDbContextFactory<AuthorityDbContext>
        {
            public AuthorityDbContext CreateDbContext()
            {
                var options = new DbContextOptionsBuilder<AuthorityDbContext>()
                    .UseNpgsql("Host=unused.invalid;Database=unused;Username=unused;Password=unused")
                    .AddInterceptors(database)
                    .Options;
                var context = new AuthorityDbContext(options);
                database.contexts.Add(context);
                return context;
            }
        }

        private sealed class FakeTransaction(FakeDatabase database, DbConnection connection, IsolationLevel isolationLevel) : DbTransaction
        {
            public override IsolationLevel IsolationLevel => isolationLevel;

            protected override DbConnection DbConnection => connection;

            public override void Commit()
            {
            }

            public override void Rollback()
            {
            }

            protected override void Dispose(bool disposing)
            {
                database.TransactionsDisposed++;
                base.Dispose(disposing);
            }
        }

        private sealed class FakeCommand(FakeDatabase database) : DbCommand
        {
            private readonly NpgsqlCommand parameters = new();

            [System.Diagnostics.CodeAnalysis.AllowNull]
            public override string CommandText { get; set; } = string.Empty;

            public override int CommandTimeout { get; set; }

            public override CommandType CommandType { get; set; }

            public override bool DesignTimeVisible { get; set; }

            public override UpdateRowSource UpdatedRowSource { get; set; }

            protected override DbConnection? DbConnection { get; set; }

            protected override DbParameterCollection DbParameterCollection => parameters.Parameters;

            protected override DbTransaction? DbTransaction { get; set; }

            public override void Cancel()
            {
            }

            public override int ExecuteNonQuery()
            {
                database.Commands++;
                if (database.CommandFailure is not null)
                {
                    throw database.CommandFailure;
                }

                return 0;
            }

            public override object? ExecuteScalar() => throw new NotSupportedException();

            public override void Prepare()
            {
            }

            protected override DbParameter CreateDbParameter() => parameters.CreateParameter();

            protected override DbDataReader ExecuteDbDataReader(CommandBehavior behavior) => throw new NotSupportedException();

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    parameters.Dispose();
                }

                base.Dispose(disposing);
            }
        }
    }
}
