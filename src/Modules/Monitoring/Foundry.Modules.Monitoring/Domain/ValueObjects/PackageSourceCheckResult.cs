namespace Foundry.Modules.Monitoring.Domain.ValueObjects;

/// <summary>
/// What one check of a Package Source with one credential found: the feed <see cref="Answered"/> with a verdict, or it
/// was <see cref="Unreachable"/>. Only an answer is a verdict; an Unreachable result never is one by itself.
/// </summary>
internal abstract record PackageSourceCheckResult
{
    private PackageSourceCheckResult() { }

    public static implicit operator PackageSourceCheckResult(PackageSourceVerdict.Probed verdict) => new Answered(verdict);

    /// <summary>The feed answered: Readable, or Unreadable because it refused the credential or is not a NuGet v3 feed.</summary>
    internal sealed record Answered : PackageSourceCheckResult
    {
        internal Answered(PackageSourceVerdict.Probed verdict)
        {
            ArgumentNullException.ThrowIfNull(verdict);
            Verdict = verdict;
        }

        public PackageSourceVerdict.Probed Verdict { get; }
    }

    /// <summary>
    /// The feed did not answer usefully: the check deadline, a transport or DNS failure, a 5xx or a 429.
    /// <see cref="HttpStatus"/> is null when no status came back; <see cref="Reason"/> is one line, for example
    /// "probe timed out".
    /// </summary>
    internal sealed record Unreachable : PackageSourceCheckResult
    {
        internal Unreachable(int? httpStatus, string reason)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(reason);
            HttpStatus = httpStatus;
            Reason = reason;
        }

        public int? HttpStatus { get; }

        public string Reason { get; }
    }
}
