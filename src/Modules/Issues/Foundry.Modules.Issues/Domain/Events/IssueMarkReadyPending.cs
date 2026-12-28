using Foundry.Modules.Issues.Contracts;
using Foundry.Modules.Monitoring.Contracts;
using Foundry.Shared;

namespace Foundry.Modules.Issues.Domain.Events;

public sealed record IssueMarkReadyPending(
    IssueId IssueId,
    MonitoredRepositoryId MonitoredRepositoryId,
    int IssueNumber) : IDomainEvent, IIssueStateChanged;
