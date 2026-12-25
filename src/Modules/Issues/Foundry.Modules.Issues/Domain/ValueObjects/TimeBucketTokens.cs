namespace Foundry.Modules.Issues.Domain.ValueObjects;

/// <summary>The wire token of each <see cref="TimeBucket"/>, as the Timeline serves it.</summary>
internal static class TimeBucketTokens
{
    public const string ClaudeWorking = "claude_working";
    public const string FoundryCode = "foundry_code";
    public const string Waiting = "waiting";
    public const string You = "you";

    public static string ToToken(TimeBucket bucket) =>
        bucket switch
        {
            TimeBucket.ClaudeWorking => ClaudeWorking,
            TimeBucket.FoundryCode => FoundryCode,
            TimeBucket.Waiting => Waiting,
            TimeBucket.You => You,
            _ => throw new InvalidOperationException($"Unknown time bucket: {bucket}"),
        };
}
