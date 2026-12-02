using Foundry.Shared;

namespace Foundry.Modules.Improvement.Domain.Filing;

/// <summary>
/// The title and body an issue is filed with: composed by code for the preview, then confirmed or edited by the operator.
/// Neither is blank, the title fits <see cref="MaxTitleLength"/> and the body <see cref="MaxBodyLength"/> characters.
/// </summary>
internal sealed record IssueText
{
    public const int MaxTitleLength = 256;
    public const int MaxBodyLength = 20_000;

    public const string InvalidCode = "Improvement.InvalidIssueText";

    private IssueText(string title, string body)
    {
        Title = title;
        Body = body;
    }

    public string Title { get; }

    public string Body { get; }

    public static Result<IssueText> Create(string? title, string? body)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return Invalid("The issue title must not be blank.");
        }

        if (string.IsNullOrWhiteSpace(body))
        {
            return Invalid("The issue body must not be blank.");
        }

        string trimmedTitle = title.Trim();
        string trimmedBody = body.Trim();

        if (trimmedTitle.Length > MaxTitleLength)
        {
            return Invalid($"The issue title is {trimmedTitle.Length} characters; at most {MaxTitleLength} are allowed.");
        }

        if (trimmedBody.Length > MaxBodyLength)
        {
            return Invalid($"The issue body is {trimmedBody.Length} characters; at most {MaxBodyLength} are allowed.");
        }

        return Result<IssueText>.Ok(new IssueText(trimmedTitle, trimmedBody));
    }

    private static Result<IssueText> Invalid(string message) =>
        Result<IssueText>.Fail(new Error(InvalidCode, message));
}
