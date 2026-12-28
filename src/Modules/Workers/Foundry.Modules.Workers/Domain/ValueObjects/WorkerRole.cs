namespace Foundry.Modules.Workers.Domain.ValueObjects;

/// <summary>
/// The job a worker run is dispatched to do (ADR 0095). Each role brings its own Claude Code plugin and prompts
/// from <c>workers/roles/&lt;role&gt;/</c>, plus the <see cref="SharedFolder"/> plugin loaded for every role. Role names
/// come from code: a role listed in <see cref="All"/> without a folder fails the unit tests and the startup image build.
/// Each role declares the <see cref="WorkerCapability"/> it runs under and the <see cref="PrincipleSection"/>s its
/// system prompt carries in code, never in its folder (ADR 0098).
/// </summary>
public sealed record WorkerRole
{
    /// <summary>The folder of the plugin the entrypoint loads for every role. It is never a role itself.</summary>
    public const string SharedFolder = "shared";

    /// <summary>Judges whether an issue is ready to implement and classifies it. Returns a verdict only.</summary>
    public static readonly WorkerRole Triage = new(
        "triage",
        WorkerCapability.Restricted,
        // Triage judges an issue before any code exists; Testing and Code lines can only be judged in a diff.
        PrincipleSectionSet.Of(PrincipleSection.Design, PrincipleSection.DomainModelling),
        carriesDecisionRule: true,
        carriesLanguageRules: false,
        loadsCodeIntelligence: true);

    public static readonly WorkerRole Implement = new(
        "implement",
        WorkerCapability.Full,
        PrincipleSectionSet.Of(
            PrincipleSection.Testing,
            PrincipleSection.Design,
            PrincipleSection.Code,
            PrincipleSection.DomainModelling),
        carriesDecisionRule: true,
        carriesLanguageRules: true,
        loadsCodeIntelligence: true);

    /// <summary>
    /// Judges whether an implementation pull request is correct and meets its issue (ADR 0113). Returns a verdict only.
    /// </summary>
    public static readonly WorkerRole Review = new(
        "review",
        WorkerCapability.Restricted,
        // The reviewer judges against exactly the sections the implementer received, never a rule it was not given.
        Implement.PrincipleSections,
        carriesDecisionRule: true,
        carriesLanguageRules: Implement.CarriesLanguageRules,
        loadsCodeIntelligence: true);

    /// <summary>
    /// Diagnoses why the runs behind one finished issue went badly. Its run never claims the issue it reads, so the issue
    /// keeps its state. Returns a verdict only.
    /// </summary>
    public static readonly WorkerRole Postmortem = new(
        "postmortem",
        WorkerCapability.Restricted,
        PrincipleSectionSet.None,
        carriesDecisionRule: false,
        carriesLanguageRules: false,
        loadsCodeIntelligence: false,
        RunSubjectKind.FinishedIssue);

    /// <summary>
    /// Audits the whole of Foundry from the Metrics Packet, the current suggestions and, when available, a read-only
    /// checkout of Foundry's source at the running commit. Its run belongs to no issue. Returns a verdict only.
    /// </summary>
    public static readonly WorkerRole Retrospective = new(
        "retrospective",
        WorkerCapability.Restricted,
        PrincipleSectionSet.None,
        carriesDecisionRule: false,
        carriesLanguageRules: false,
        loadsCodeIntelligence: false,
        RunSubjectKind.None);

    /// <summary>
    /// Tries to prove one suggestion wrong against a read-only checkout of Foundry's source and, when the suggestion
    /// targets a repository, that repository's default branch (ADR 0144). Its run belongs to no issue. Returns a verdict
    /// only.
    /// </summary>
    public static readonly WorkerRole Vetting = new(
        "vetting",
        WorkerCapability.Restricted,
        PrincipleSectionSet.None,
        carriesDecisionRule: false,
        carriesLanguageRules: false,
        loadsCodeIntelligence: false,
        RunSubjectKind.None);

    /// <summary>Every role Foundry can dispatch, in display order.</summary>
    public static readonly IReadOnlyList<WorkerRole> All = [Triage, Implement, Review, Postmortem, Retrospective, Vetting];

    private WorkerRole(
        string name,
        WorkerCapability capability,
        PrincipleSectionSet principleSections,
        bool carriesDecisionRule,
        bool carriesLanguageRules,
        bool loadsCodeIntelligence,
        RunSubjectKind subjectKind = RunSubjectKind.ClaimedIssue)
    {
        Name = name;
        Capability = capability;
        PrincipleSections = principleSections;
        CarriesDecisionRule = carriesDecisionRule;
        CarriesLanguageRules = carriesLanguageRules;
        LoadsCodeIntelligence = loadsCodeIntelligence;
        SubjectKind = subjectKind;
    }

    public string Name { get; }

    /// <summary>The capability profile runs of this role get.</summary>
    public WorkerCapability Capability { get; }

    /// <summary>The Principle Sections this role's system prompt carries.</summary>
    public PrincipleSectionSet PrincipleSections { get; }

    /// <summary>
    /// Whether this role's system prompt carries the ask-or-decide rule (ADR 0123) from <c>shared/prompts/decisions.md</c>.
    /// </summary>
    public bool CarriesDecisionRule { get; }

    /// <summary>
    /// Whether runs of this role get the Language Rules under <c>workers/languages/</c> (ADR 0135): the container carries
    /// <c>WORKER_LANGUAGE_RULES=on</c>, which arms the shared plugin's loader hook and the language plugins.
    /// </summary>
    public bool CarriesLanguageRules { get; }

    /// <summary>
    /// Whether a run of this role loads code intelligence: the entrypoint restores the repository and loads the C#
    /// language server only when it does (<c>WORKER_CODE_INTELLIGENCE</c>).
    /// </summary>
    public bool LoadsCodeIntelligence { get; }

    /// <summary>
    /// Whether a run of this role claims its issue and reports its outcome to it. A role that does not claim reads a
    /// finished issue and never moves it.
    /// </summary>
    public bool ClaimsIssue => SubjectKind == RunSubjectKind.ClaimedIssue;

    /// <summary>What a run of this role is for: a claimed issue, a finished issue it never claims, or no issue.</summary>
    public RunSubjectKind SubjectKind { get; }

    /// <summary>
    /// Rehydrates a role recorded on a worker run. Unknown names are kept as recorded so history from a role
    /// that was later removed still loads; such a role is never dispatched, is <see cref="WorkerCapability.Restricted"/>
    /// so it can never be mistaken for one with full access, and carries no principle sections, no decision rule, no
    /// Language Rules and no code intelligence.
    /// </summary>
    public static WorkerRole FromStored(string name) =>
        All.FirstOrDefault(role => string.Equals(role.Name, name, StringComparison.Ordinal))
            ?? new WorkerRole(
                name,
                WorkerCapability.Restricted,
                PrincipleSectionSet.None,
                carriesDecisionRule: false,
                carriesLanguageRules: false,
                loadsCodeIntelligence: false);

    public override string ToString() => Name;
}
