using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.Accounts.Rotation;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Eligibility;
using Foundry.Modules.Monitoring.Features.NamespaceDerivation;
using Foundry.Modules.Monitoring.Features.Repositories.Claims;
using Foundry.Testing;
using Foundry.WebApi.Persistence;

using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Features.Repositories.Claims.ClaimRecheckTests;

public sealed class RederiveAccountAsync : IAsyncDisposable
{
    private readonly SqliteConnection _connection;
    private readonly FoundryDbContext _dbContext;
    private readonly RecordingNamespaceDeriver _deriver = new();

    public RederiveAccountAsync()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        DbContextOptions<FoundryDbContext> options = new DbContextOptionsBuilder<FoundryDbContext>()
            .UseSqlite(_connection)
            .Options;

        _dbContext = new FoundryDbContext(options);
        _dbContext.Database.EnsureCreated();
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await _dbContext.DisposeAsync();
        await _connection.DisposeAsync();
    }

    private ClaimRecheck BuildSut() =>
        new(
            _dbContext,
            new UnclaimedRepositories(
                _dbContext,
                new CredentialResolver(_dbContext, NullLogger<CredentialResolver>.Instance)),
            _deriver,
            new CredentialRotationService(
                _dbContext,
                new RepositoryEligibilityDiffer(_dbContext, new NullEligibilityEvaluator(), new NullDomainEventDispatcher())),
            NullLogger<ClaimRecheck>.Instance);

    [Fact]
    public async Task WhenTheAccountNoLongerExists_ReportsItDerivedWithoutAProviderCall()
    {
        // Act
        bool derived = await BuildSut().RederiveAccountAsync(
            CredentialId.New(),
            TestContext.Current.CancellationToken);

        // Assert
        derived.ShouldBeTrue();
        _deriver.WasCalled.ShouldBeFalse();
    }

    private sealed class RecordingNamespaceDeriver : INamespaceDeriver
    {
        public bool WasCalled { get; private set; }

        public Task<NamespaceDerivationOutcome> DeriveAsync(
            Credential credential,
            CancellationToken cancellationToken)
        {
            WasCalled = true;
            return Task.FromResult<NamespaceDerivationOutcome>(new NamespaceDerivationOutcome.Unavailable());
        }

        public Task<NamespaceDerivationOutcome> DeriveAsync(
            Uri apiBaseUrl,
            string token,
            bool isGitLab,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NullEligibilityEvaluator : IRepositoryEligibilityEvaluator
    {
        public Task EvaluateFullyAndStoreAsync(
            MonitoredRepository repo,
            DateTimeOffset now,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;

        public Task EvaluateBranchRulesAndStoreAsync(
            MonitoredRepository repo,
            CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }
}
