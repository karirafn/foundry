using Foundry.Modules.Workers.Domain.ValueObjects;
using Foundry.Modules.Workers.Features.DependencyScan;

namespace Foundry.UnitTests.Modules.Workers.Features.Dispatch.WorkerRunStarterTests;

/// <summary>Records each scan request and answers with fixed facts, or throws when given an exception.</summary>
internal sealed class FakeDependencyScanner(DependencyScanFacts? facts = null, Exception? throws = null) : IDependencyScanner
{
    private readonly List<DependencyScanRequest> _requests = [];

    public IReadOnlyList<DependencyScanRequest> Requests => _requests;

    public Task<DependencyScanFacts> ScanAsync(DependencyScanRequest request, CancellationToken cancellationToken)
    {
        _requests.Add(request);

        if (throws is not null)
        {
            throw throws;
        }

        return Task.FromResult(facts ?? DependencyScanFacts.Derive(
            [ToolScanReport.FromCommits(DependencyScanTool.Dotnet, ScanStatus.Scanned, [], ScanStatus.Scanned, [])]));
    }
}
