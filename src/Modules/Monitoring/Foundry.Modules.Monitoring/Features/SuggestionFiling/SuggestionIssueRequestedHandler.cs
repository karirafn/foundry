using Foundry.Modules.Improvement.Contracts.Events;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Commands;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.Providers;
using Foundry.Modules.Monitoring.Features.Providers.IssueFiling;
using Foundry.Shared;

using Microsoft.EntityFrameworkCore;

namespace Foundry.Modules.Monitoring.Features.SuggestionFiling;

/// <summary>
/// Files a suggestion's issue on its repository with the account token. The outbox delivers at least once, so the
/// repository's recent open issues are first searched for the suggestion's marker and a found issue is reported instead of a
/// second one. Only the requested labels the repository defines are applied, and the labels the provider reports back
/// decide whether the trigger label stuck. A transient failure throws so the relay retries; any other failure is
/// reported as <see cref="SuggestionIssueFilingFailed"/>.
/// </summary>
[IntegrationEventHandlerIdentity("Monitoring.SuggestionIssueRequested")]
internal sealed class SuggestionIssueRequestedHandler(
    DbContext dbContext,
    ICredentialResolver credentialResolver,
    IIssueProviderFactory providerFactory,
    IIntegrationEventDispatcher integrationEvents) : IIntegrationEventHandler<SuggestionIssueRequested>
{
    public async Task HandleAsync(SuggestionIssueRequested @event, CancellationToken cancellationToken)
    {
        Result<(IIssueProvider Provider, MonitoredRepository Repo)> resolved = await RepositoryProviderResolution.ResolveAsync(
            dbContext,
            credentialResolver,
            providerFactory,
            MonitoredRepositoryId.From(@event.RepositoryId),
            cancellationToken);

        if (resolved is Result<(IIssueProvider, MonitoredRepository)>.Failure unresolved)
        {
            await FailAsync(@event, unresolved.Error, cancellationToken);
            return;
        }

        (IIssueProvider provider, MonitoredRepository repo) = ((Result<(IIssueProvider, MonitoredRepository)>.Success)resolved).Value;
        string marker = SuggestionIssueRequested.MarkerFor(@event.SuggestionId);

        Result<MarkerSearch> search = await provider.FindIssueByMarkerAsync(repo.Slug, marker, cancellationToken);

        switch (search)
        {
            case Result<MarkerSearch>.Failure failure:
                await FailAsync(@event, failure.Error, cancellationToken);
                return;
            case Result<MarkerSearch>.Success { Value: MarkerSearch.Found found }:
                await FiledAsync(@event, found.Issue, cancellationToken);
                return;
        }

        Result<IReadOnlyList<string>> labelsRead = await provider.ListLabelsAsync(repo.Slug, cancellationToken);

        if (labelsRead is Result<IReadOnlyList<string>>.Failure labelsFailure)
        {
            await FailAsync(@event, labelsFailure.Error, cancellationToken);
            return;
        }

        HashSet<string> defined = new(((Result<IReadOnlyList<string>>.Success)labelsRead).Value, StringComparer.OrdinalIgnoreCase);
        List<string> labels = [.. @event.Labels.Where(defined.Contains)];

        Result<FiledIssue> created = await provider.CreateIssueAsync(
            repo.Slug,
            @event.Title,
            $"{@event.Body}\n\n{marker}",
            labels,
            cancellationToken);

        switch (created)
        {
            case Result<FiledIssue>.Failure failure:
                await FailAsync(@event, failure.Error, cancellationToken);
                return;
            case Result<FiledIssue>.Success { Value: var issue }:
                await FiledAsync(@event, issue, cancellationToken);
                return;
        }
    }

    private Task FiledAsync(SuggestionIssueRequested @event, FiledIssue issue, CancellationToken cancellationToken) =>
        integrationEvents.DispatchAsync(
            [
                new SuggestionIssueFiled(
                    @event.SuggestionId,
                    issue.Number,
                    issue.Url,
                    TriggerLabelApplied: issue.Labels.Contains(SuggestionIssueRequested.TriggerLabel, StringComparer.OrdinalIgnoreCase)),
            ],
            cancellationToken);

    private Task FailAsync(SuggestionIssueRequested @event, Error error, CancellationToken cancellationToken)
    {
        if (error.Code == RunPublishingErrors.TransientCode)
        {
            throw new InvalidOperationException(error.Message);
        }

        return integrationEvents.DispatchAsync(
            [new SuggestionIssueFilingFailed(@event.SuggestionId, error.Message)],
            cancellationToken);
    }
}
