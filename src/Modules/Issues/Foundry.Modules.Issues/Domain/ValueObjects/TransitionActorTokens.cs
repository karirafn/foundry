namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>The wire token of each <see cref="TransitionActor"/>, as the transition log's <c>actor</c> column stores it.</summary>
internal static class TransitionActorTokens
{
    public const string System = "system";
    public const string Operator = "operator";
    public const string Person = "person";

    public static string ToToken(TransitionActor actor) =>
        actor switch
        {
            TransitionActor.System => System,
            TransitionActor.Operator => Operator,
            TransitionActor.Person => Person,
            _ => throw new InvalidOperationException($"Unknown transition actor: {actor}"),
        };

    public static TransitionActor FromToken(string token) =>
        token switch
        {
            System => TransitionActor.System,
            Operator => TransitionActor.Operator,
            Person => TransitionActor.Person,
            _ => throw new InvalidOperationException($"Stored transition actor '{token}' is not a known actor."),
        };
}
