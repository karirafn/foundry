using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

using Shouldly;

using Xunit;

namespace Foundry.UnitTests.Modules.Workers.Domain.ValueObjects.DispatchContextKindTests;

public sealed class Of
{
    public static TheoryData<DispatchContext, string> Contexts => new()
    {
        { new DispatchContext.Fresh("feat/1-a"), "fresh" },
        { new DispatchContext.Revision("feat/1-a", "https://github.com/o/r/pull/2", new RevisionTrigger.RebaseConflict()), "revision" },
        { new DispatchContext.Continuation("feat/1-a"), "continuation" },
        { new DispatchContext.Triage(), "triage" },
        { new DispatchContext.Review("feat/1-a", "https://github.com/o/r/pull/2", "abc"), "review" },
    };

    [Theory]
    [MemberData(nameof(Contexts))]
    public void IsNamedAfterTheContextsDiscriminator(DispatchContext context, string expected)
    {
        // Act
        DispatchContextKind kind = DispatchContextKind.Of(context);

        // Assert
        kind.Name.ShouldBe(expected);
    }

    [Theory]
    [InlineData("fresh")]
    [InlineData("revision")]
    [InlineData("continuation")]
    [InlineData("triage")]
    [InlineData("review")]
    public void AStoredNameReadsAsTheSameKind(string name)
    {
        // Act
        DispatchContextKind kind = DispatchContextKind.FromStored(name);

        // Assert
        kind.ShouldBeSameAs(DispatchContextKind.All.Single(candidate => candidate.Name == name));
    }

    [Fact]
    public void AnUnknownStoredNameIsKeptAsRecorded()
    {
        // Act
        DispatchContextKind kind = DispatchContextKind.FromStored("retired");

        // Assert
        kind.Name.ShouldBe("retired");
    }
}
