using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Testing;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.MonitoredRepositoryTests;

public sealed class PublishHoldWith
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Verdicts => ["never-probed", "granted", "denied", "transport", "rate-limited", "access-refused"];

    public static TheoryData<string, string> UnusableTokensByVerdict
    {
        get
        {
            TheoryData<string, string> data = [];
            foreach (string usability in new[] { "invalid", "unreadable", "absent" })
            {
                foreach (string verdict in Verdicts)
                {
                    data.Add(usability, verdict);
                }
            }

            return data;
        }
    }

    private static MonitoredRepository CreateRepository(string verdictName)
    {
        MonitoredRepository repository = MonitoredRepository.Create(
            RepositorySlug.Create("octocat/hello-world").ValueOrThrow(), "github.com", null).ValueOrThrow();

        WriteProbeVerdict? verdict = verdictName switch
        {
            "never-probed" => null,
            "granted" => new WriteProbeVerdict.Granted(),
            "denied" => new WriteProbeVerdict.Denied(Now),
            "transport" => new WriteProbeVerdict.Unknown(Now, UnknownReason.Transport),
            "rate-limited" => new WriteProbeVerdict.Unknown(Now, UnknownReason.RateLimited),
            "access-refused" => new WriteProbeVerdict.Unknown(null, UnknownReason.AccessRefused),
            _ => throw new ArgumentOutOfRangeException(nameof(verdictName), verdictName, null),
        };

        if (verdict is not null)
        {
            repository.SetWriteProbeVerdict(verdict);
        }

        return repository;
    }

    private static TokenUsability Usability(string name) => name switch
    {
        "invalid" => new TokenUsability.Invalid("token"),
        "unreadable" => new TokenUsability.Unreadable(),
        "absent" => new TokenUsability.Absent(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory]
    [MemberData(nameof(UnusableTokensByVerdict))]
    public void AnUnusableToken_HoldsForTheToken_WhateverTheProbeSaid(string usability, string verdict)
    {
        // Arrange
        MonitoredRepository repository = CreateRepository(verdict);

        // Act
        PublishHold hold = repository.PublishHoldWith(Usability(usability));

        // Assert
        hold.ShouldBe(PublishHold.TokenUnusable);
    }

    [Theory]
    [InlineData("never-probed", PublishHold.None)]
    [InlineData("granted", PublishHold.None)]
    [InlineData("transport", PublishHold.None)]
    [InlineData("rate-limited", PublishHold.None)]
    [InlineData("access-refused", PublishHold.WriteAccessRefused)]
    [InlineData("denied", PublishHold.WriteAccessDenied)]
    public void AUsableToken_HoldsByTheWriteProbeVerdict(string verdict, PublishHold expected)
    {
        // Arrange
        MonitoredRepository repository = CreateRepository(verdict);

        // Act
        PublishHold hold = repository.PublishHoldWith(new TokenUsability.Usable("token"));

        // Assert
        hold.ShouldBe(expected);
    }
}
