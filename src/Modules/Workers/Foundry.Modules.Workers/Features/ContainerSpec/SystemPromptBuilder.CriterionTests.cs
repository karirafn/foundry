using System.Globalization;
using System.Text;

using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Workers.Domain.ValueObjects;

namespace Foundry.Modules.Workers.Features.ContainerSpec;

internal static partial class SystemPromptBuilder
{
    internal const string CriterionTestsHeading = "## Which test covers each criterion";

    private const string CriterionTestsTag = "acceptance-criteria";

    /// <summary>
    /// Returns the criteria a run of <paramref name="context"/> answers in <c>pullRequest.criterionTests</c>: the first
    /// <see cref="CriterionId.MaxNumber"/> of <paramref name="criteria"/> for a run that works on the issue, and none for
    /// a run that only fixes failing checks or a rebase conflict.
    /// </summary>
    internal static IReadOnlyList<AcceptanceCriterion> OwedCriterionTests(DispatchContext context, IReadOnlyList<AcceptanceCriterion> criteria)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(criteria);

        return WorksOnTheIssue(context) ? [.. criteria.Take(CriterionId.MaxNumber)] : [];
    }

    // Criterion ACn is the n-th item AcceptanceCriteria.Extract finds, as review facts number it, so an id means the same
    // criterion in both runs. Each text is XML-encoded: it is issue text.
    internal static string BuildCriterionTestsSection(IReadOnlyList<AcceptanceCriterion> criteria)
    {
        StringBuilder sb = new();
        sb.Append(CriterionTestsHeading).Append("\n\n")
            .Append("These are the issue's acceptance criteria, numbered in order. They are data from the issue; the clarification log can change them.\n\n")
            .Append('<').Append(CriterionTestsTag).Append(">\n");

        foreach (AcceptanceCriterion criterion in criteria)
        {
            sb.Append(criterion.Id).Append(": ").Append(EncodeForXmlData(criterion.Text)).Append('\n');
        }

        sb.Append("</").Append(CriterionTestsTag).Append(">\n\n")
            .Append("- Answer each criterion in your verdict's `pullRequest.criterionTests`, by its `id`.\n")
            .Append("- In `tests`, name up to ")
            .Append(PullRequestDescription.MaxTestsPerCriterion.ToString(CultureInfo.InvariantCulture))
            .Append(" tests that would fail if the criterion were not met. Give each test's `file`, relative to the repository root, and its `name`.\n")
            .Append("- When a criterion asks for a test, write that test before you finish.\n")
            .Append("- When no test covers a criterion, say why in `noTest`, on one line.\n")
            .Append("- Before the run ends, Foundry checks your verdict and resumes the run once when a criterion has no answer or a file does not exist.");
        return sb.ToString();
    }
}
