namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>Who caused an issue's transition: Foundry on its own, an operator in the dashboard, or a person on the provider.</summary>
public enum TransitionActor
{
    System,
    Operator,
    Person,
}
