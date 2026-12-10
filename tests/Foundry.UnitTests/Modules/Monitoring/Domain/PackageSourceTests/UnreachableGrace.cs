using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.Events;
using Foundry.Modules.Monitoring.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Monitoring.Domain.PackageSourceTests;

public sealed class UnreachableGrace
{
    private static readonly DateTimeOffset At1505 = new(2026, 12, 10, 15, 5, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset At1535 = new(2026, 12, 10, 15, 35, 0, TimeSpan.Zero);
    private static readonly ProbeCredential Account = new ProbeCredential.Account(CredentialId.New());

    private static PackageSourceCheckResult.Unreachable TimedOut() => new(null, "probe timed out");

    private static PackageSource ReadableSource()
    {
        PackageSource source = PackageSource.Create(new Uri("https://gitlab.com/api/v4/groups/1/-/packages/nuget/index.json"));
        source.RecordProbe(Account, 1, new PackageSourceVerdict.Readable(), At1505);
        source.ClearDomainEvents();
        return source;
    }

    private static PackageSource ReadableSourceUnreachableSince1535()
    {
        PackageSource source = ReadableSource();
        source.RecordProbe(Account, 1, TimedOut(), At1535);
        source.ClearDomainEvents();
        return source;
    }

    [Fact]
    public void WhenReadableAndAnUnreachableResultArrives_KeepsReadableAndStartsUnreachableSince()
    {
        // Arrange
        PackageSource source = ReadableSource();

        // Act
        source.RecordProbe(Account, 1, TimedOut(), At1535);

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(new PackageSourceVerdict.Readable()),
            () => source.UnreachableFor(Account).ShouldBe(new PackageSourceUnreachable(At1535, "probe timed out")),
            () => source.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenUnreachableFiftyFiveMinutes_KeepsReadableAndTheFirstSince()
    {
        // Arrange
        PackageSource source = ReadableSourceUnreachableSince1535();

        // Act
        source.RecordProbe(Account, 1, new PackageSourceCheckResult.Unreachable(503, "service index returned 503"), At1535.AddMinutes(55));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(new PackageSourceVerdict.Readable()),
            () => source.UnreachableFor(Account).ShouldBe(new PackageSourceUnreachable(At1535, "service index returned 503")),
            () => source.LastCheckedAt(Account).ShouldBe(At1535.AddMinutes(55)),
            () => source.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenUnreachableSixtyMinutes_RecordsUnreadableNamingSinceAndRaisesTheEvent()
    {
        // Arrange
        PackageSource source = ReadableSourceUnreachableSince1535();

        // Act
        source.RecordProbe(Account, 1, TimedOut(), At1535.AddMinutes(60));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(
                new PackageSourceVerdict.Unreadable(null, "unreachable since 2026-12-10T15:35:00Z: probe timed out")),
            () => source.UnreachableFor(Account).ShouldBe(new PackageSourceUnreachable(At1535, "probe timed out")),
            () => source.DomainEvents.ShouldBe([new PackageSourceReadabilityChanged(source.Id, source.ServiceIndexUrl)]));
    }

    [Fact]
    public void WhenTheHourBlockedAndAReadableAnswerArrives_RecordsReadableClearsSinceAndRaisesTheEvent()
    {
        // Arrange
        PackageSource source = ReadableSourceUnreachableSince1535();
        source.RecordProbe(Account, 1, TimedOut(), At1535.AddMinutes(60));
        source.ClearDomainEvents();

        // Act
        source.RecordProbe(Account, 1, new PackageSourceVerdict.Readable(), At1535.AddMinutes(75));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(new PackageSourceVerdict.Readable()),
            () => source.UnreachableFor(Account).ShouldBeNull(),
            () => source.DomainEvents.ShouldBe([new PackageSourceReadabilityChanged(source.Id, source.ServiceIndexUrl)]));
    }

    [Fact]
    public void WhenUnreachableAndARefusalArrives_RecordsUnreadableAtOnceAndClearsSince()
    {
        // Arrange
        PackageSource source = ReadableSourceUnreachableSince1535();

        // Act
        source.RecordProbe(Account, 1, new PackageSourceVerdict.Unreadable(401, "registration lookup returned 401"), At1535.AddMinutes(15));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(new PackageSourceVerdict.Unreadable(401, "registration lookup returned 401")),
            () => source.UnreachableFor(Account).ShouldBeNull(),
            () => source.DomainEvents.ShouldBe([new PackageSourceReadabilityChanged(source.Id, source.ServiceIndexUrl)]));
    }

    [Fact]
    public void WhenUnreachableAndAReadableAnswerArrivesWithinTheHour_ClearsSinceWithoutAnEvent()
    {
        // Arrange
        PackageSource source = ReadableSourceUnreachableSince1535();

        // Act
        source.RecordProbe(Account, 1, new PackageSourceVerdict.Readable(), At1535.AddMinutes(10));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.UnreachableFor(Account).ShouldBeNull(),
            () => source.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenNeverCheckedAndUnreachable_StaysUncheckedAndStartsSince()
    {
        // Arrange
        PackageSource source = PackageSource.Create(new Uri("https://gitlab.com/api/v4/groups/1/-/packages/nuget/index.json"));

        // Act
        source.RecordProbe(Account, 1, TimedOut(), At1535);

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(new PackageSourceVerdict.Unchecked()),
            () => source.UnreachableFor(Account).ShouldBe(new PackageSourceUnreachable(At1535, "probe timed out")),
            () => source.LastCheckedAt(Account).ShouldBe(At1535),
            () => source.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenNeverCheckedAndUnreachablePastTheHour_StaysUnchecked()
    {
        // Arrange
        PackageSource source = PackageSource.Create(new Uri("https://gitlab.com/api/v4/groups/1/-/packages/nuget/index.json"));
        source.RecordProbe(Account, 1, TimedOut(), At1535);

        // Act
        source.RecordProbe(Account, 1, TimedOut(), At1535.AddMinutes(65));

        // Assert
        source.VerdictFor(Account).ShouldBe(new PackageSourceVerdict.Unchecked());
    }

    [Fact]
    public void WhenRefusedAndUnreachableWithinTheHour_StaysUnreadableWithItsReason()
    {
        // Arrange
        PackageSource source = ReadableSource();
        source.RecordProbe(Account, 1, new PackageSourceVerdict.Unreadable(401, "registration lookup returned 401"), At1535);
        source.ClearDomainEvents();

        // Act
        source.RecordProbe(Account, 1, TimedOut(), At1535.AddMinutes(15));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(new PackageSourceVerdict.Unreadable(401, "registration lookup returned 401")),
            () => source.UnreachableFor(Account).ShouldBe(new PackageSourceUnreachable(At1535.AddMinutes(15), "probe timed out")),
            () => source.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenRefusedAndUnreachablePastTheHour_StaysUnreadableNamingSince()
    {
        // Arrange
        PackageSource source = ReadableSource();
        source.RecordProbe(Account, 1, new PackageSourceVerdict.Unreadable(401, "registration lookup returned 401"), At1535);
        source.RecordProbe(Account, 1, TimedOut(), At1535.AddMinutes(5));
        source.ClearDomainEvents();

        // Act
        source.RecordProbe(Account, 1, new PackageSourceCheckResult.Unreachable(502, "service index returned 502"), At1535.AddMinutes(65));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(Account).ShouldBe(
                new PackageSourceVerdict.Unreadable(502, "unreachable since 2026-12-10T15:40:00Z: service index returned 502")),
            () => source.DomainEvents.ShouldBeEmpty());
    }

    [Fact]
    public void WhenUnreachablePastTheHourWithALongReason_TruncatesTheStoredReason()
    {
        // Arrange
        PackageSource source = ReadableSourceUnreachableSince1535();

        // Act
        source.RecordProbe(Account, 1, new PackageSourceCheckResult.Unreachable(null, new string('x', 300)), At1535.AddMinutes(60));

        // Assert
        source.VerdictFor(Account).ShouldBeOfType<PackageSourceVerdict.Unreadable>().Reason.Length.ShouldBe(300);
    }

    [Fact]
    public void WhenARegisteredCredentialIsReplacedWhileUnreachable_TheNewCredentialStartsItsOwnSince()
    {
        // Arrange
        PackageSource source = PackageSource.Create(new Uri("https://gitlab.com/api/v4/groups/1/-/packages/nuget/index.json"));
        ProbeCredential registered = new ProbeCredential.Registered();
        source.SetCredential("ci-reader", "first-token", At1505);
        source.RecordProbe(registered, source.CredentialVersion, new PackageSourceVerdict.Readable(), At1505);
        source.RecordProbe(registered, source.CredentialVersion, TimedOut(), At1535);
        source.SetCredential("ci-reader", "second-token", At1535.AddMinutes(70));

        // Act
        source.RecordProbe(registered, source.CredentialVersion, TimedOut(), At1535.AddMinutes(70));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.VerdictFor(registered).ShouldBe(new PackageSourceVerdict.Unchecked()),
            () => source.UnreachableFor(registered).ShouldBe(new PackageSourceUnreachable(At1535.AddMinutes(70), "probe timed out")));
    }

    [Fact]
    public void EachCredentialKeepsItsOwnSince()
    {
        // Arrange
        PackageSource source = ReadableSourceUnreachableSince1535();
        ProbeCredential other = new ProbeCredential.Account(CredentialId.New());
        source.RecordProbe(other, 1, new PackageSourceVerdict.Readable(), At1505);

        // Act
        source.RecordProbe(other, 1, TimedOut(), At1535.AddMinutes(30));

        // Assert
        source.ShouldSatisfyAllConditions(
            () => source.UnreachableFor(Account)!.Since.ShouldBe(At1535),
            () => source.UnreachableFor(other)!.Since.ShouldBe(At1535.AddMinutes(30)));
    }
}
