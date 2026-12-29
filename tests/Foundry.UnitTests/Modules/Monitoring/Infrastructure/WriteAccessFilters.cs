using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Infrastructure;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure;

/// <summary>
/// Builds the write-access filter and the issue-text acceptance, each with a fresh cache unless one is passed, so no
/// answer leaks between tests. Production shares one cache between them.
/// </summary>
internal static class WriteAccessFilters
{
    public static WriteAccessCache Cache() => new(new MemoryCache(Options.Create(new MemoryCacheOptions())));

    public static WriteAccessCommentFilter Create(
        ILogger<WriteAccessCommentFilter>? logger = null,
        WriteAccessCache? cache = null) =>
        new(cache ?? Cache(), logger ?? NullLogger<WriteAccessCommentFilter>.Instance);

    public static IssueTextAcceptance CreateTextAcceptance(WriteAccessCache? cache = null) => new(cache ?? Cache());
}
