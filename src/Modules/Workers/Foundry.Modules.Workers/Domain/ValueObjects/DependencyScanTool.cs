namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>A tool the Dependency Scan runs, one per package ecosystem; it names the ecosystem of its findings too.</summary>
public enum DependencyScanTool
{
    Dotnet,
    Npm,
}
