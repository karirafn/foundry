using Foundry.Modules.Monitoring.Features.Providers.Comments;
using Foundry.Modules.Monitoring.Infrastructure;

using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Foundry.UnitTests.Modules.Monitoring.Infrastructure;

/// <summary>Builds the write-access filter with a fresh cache, so no answer leaks between tests.</summary>
internal static class WriteAccessFilters
{
    public static WriteAccessCommentFilter Create(ILogger<WriteAccessCommentFilter>? logger = null) =>
        new(
            new WriteAccessCache(new MemoryCache(Options.Create(new MemoryCacheOptions()))),
            logger ?? NullLogger<WriteAccessCommentFilter>.Instance);
}
