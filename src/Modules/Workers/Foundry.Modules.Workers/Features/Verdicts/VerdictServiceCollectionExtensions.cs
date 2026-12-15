using Foundry.Modules.Workers.Features.Outcome;

using Microsoft.Extensions.DependencyInjection;

namespace Foundry.Modules.Workers.Features.Verdicts;

internal static class VerdictServiceCollectionExtensions
{
    /// <summary>
    /// Registers the typed verdict parser of every role that has one, the reader that picks between them, and the
    /// outcome resolver of every verdict-only role.
    /// </summary>
    public static IServiceCollection AddWorkerVerdicts(this IServiceCollection services)
    {
        services.AddSingleton<IWorkerVerdictParser, ImplementVerdictParser>();
        services.AddSingleton<IWorkerVerdictParser, TriageVerdictParser>();
        services.AddSingleton<IWorkerVerdictParser, ReviewVerdictParser>();
        services.AddSingleton<IWorkerVerdictParser, PostmortemVerdictParser>();
        services.AddSingleton<IWorkerVerdictParser, RetrospectiveVerdictParser>();
        services.AddSingleton<IWorkerVerdictParser, VettingVerdictParser>();
        services.AddSingleton<RunVerdictReader>();
        services.AddSingleton<IVerdictOutcomeResolver, TriageOutcomeResolver>();
        services.AddSingleton<IVerdictOutcomeResolver, ReviewOutcomeResolver>();
        services.AddSingleton<IVerdictOutcomeResolver, PostmortemOutcomeResolver>();
        services.AddSingleton<IVerdictOutcomeResolver, RetrospectiveOutcomeResolver>();
        services.AddSingleton<IVerdictOutcomeResolver, VettingOutcomeResolver>();
        return services;
    }
}
