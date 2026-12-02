using Foundry.Shared;

namespace Foundry.Modules.Improvement.Contracts.Events;

/// <summary>
/// An audit was opened, so a retrospective should run for it. Requests for the same <paramref name="AuditId"/> are one
/// request.
/// </summary>
public sealed record RetrospectiveRequested(Guid AuditId) : IIntegrationEvent;
