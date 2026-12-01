using Foundry.Shared;

namespace Foundry.Modules.Improvement.Contracts.Events;

/// <summary>
/// A finished issue had friction that needs judgment, so a postmortem should run for it. <paramref name="TransitionId"/>
/// names the terminal entry the request is for: requests for the same entry are one request.
/// </summary>
public sealed record PostmortemRequested(Guid IssueId, Guid TransitionId) : IIntegrationEvent;
