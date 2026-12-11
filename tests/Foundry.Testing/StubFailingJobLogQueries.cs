using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Contracts.Queries;
using Foundry.Shared;

namespace Foundry.Testing;

/// <summary>
/// <see cref="IFailingJobLogQueries"/> stub that answers <see cref="CiJobLog.NotACiJob"/> unless a per-check result
/// is configured, and records each check it was asked about. Its test report is
/// <see cref="CiTestReport.NotApplicable"/> unless one is configured.
/// </summary>
public sealed class StubFailingJobLogQueries : IFailingJobLogQueries
{
    private readonly Dictionary<string, Func<Result<CiJobLog>>> _resultsByCheckName = new(StringComparer.Ordinal);
    private readonly List<FailingCheck> _requestedChecks = [];
    private Func<Result<CiTestReport>> _testReport = () => Result<CiTestReport>.Ok(new CiTestReport.NotApplicable());

    public IReadOnlyList<FailingCheck> RequestedChecks => _requestedChecks;

    public StubFailingJobLogQueries WithLog(
        string checkName,
        string text,
        IReadOnlyList<JobLogLine>? failureExcerpt = null,
        IReadOnlyList<FailedTest>? failedTests = null)
    {
        _resultsByCheckName[checkName] = () => Result<CiJobLog>.Ok(
            new CiJobLog.Available(text, System.Text.Encoding.UTF8.GetByteCount(text), failureExcerpt ?? [], failedTests ?? []));
        return this;
    }

    public StubFailingJobLogQueries WithFailure(string checkName)
    {
        _resultsByCheckName[checkName] = () => Result<CiJobLog>.Fail(
            new Error("Stub.JobLogReadFailed", $"Job log read failed for check {checkName}."));
        return this;
    }

    public StubFailingJobLogQueries WithException(string checkName)
    {
        _resultsByCheckName[checkName] = () => throw new HttpRequestException($"Connection reset reading {checkName}.");
        return this;
    }

    public StubFailingJobLogQueries WithTestReport(CiTestReport report)
    {
        _testReport = () => Result<CiTestReport>.Ok(report);
        return this;
    }

    public StubFailingJobLogQueries WithTestReportFailure()
    {
        _testReport = () => Result<CiTestReport>.Fail(new Error("Stub.TestReportReadFailed", "Test report read failed."));
        return this;
    }

    public StubFailingJobLogQueries WithTestReportException()
    {
        _testReport = () => throw new HttpRequestException("Connection reset reading the test report.");
        return this;
    }

    public Task<Result<CiTestReport>> GetFailingTestReportAsync(
        MonitoredRepositoryId repositoryId,
        IReadOnlyList<FailingCheck> checks,
        CancellationToken cancellationToken) =>
        Task.FromResult(_testReport());

    public Task<Result<CiJobLog>> GetFailingJobLogAsync(
        MonitoredRepositoryId repositoryId,
        FailingCheck check,
        CancellationToken cancellationToken)
    {
        _requestedChecks.Add(check);

        Result<CiJobLog> result = _resultsByCheckName.TryGetValue(check.Name, out Func<Result<CiJobLog>>? configured)
            ? configured()
            : Result<CiJobLog>.Ok(new CiJobLog.NotACiJob());

        return Task.FromResult(result);
    }
}
