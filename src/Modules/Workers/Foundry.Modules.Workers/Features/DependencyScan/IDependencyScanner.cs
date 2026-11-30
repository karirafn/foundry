using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.DependencyScan;

/// <summary>
/// The Dependency Scan step: a token-free, model-free container from the worker image that audits a reviewed change's
/// dependencies at the merge base and the reviewed commit, before the review container starts.
/// </summary>
internal interface IDependencyScanner
{
    /// <summary>
    /// Runs the scan and derives its facts. Never throws for a Docker or scan failure: a tool that could not scan is
    /// <see cref="ScanStatus.FailedStatus"/>, which leaves an approval to a person.
    /// </summary>
    Task<DependencyScanFacts> ScanAsync(DependencyScanRequest request, CancellationToken cancellationToken);
}
