using System.Net;
using System.Text.Json;

using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Shared;

namespace Foundry.Modules.Monitoring.Features.PackageSources.Probing;

/// <summary>Probes whether Foundry can read a Package Source with a credential.</summary>
internal interface IPackageSourceProber
{
    Task<PackageSourceCheckResult> ProbeAsync(
        Uri serviceIndexUrl,
        UpstreamCredential? credential,
        CancellationToken cancellationToken);
}

/// <summary>
/// Reads a source through the endpoint NuGet restore uses: <c>GET</c> the service index, which must answer 2xx with a
/// NuGet v3 index naming a <c>RegistrationsBaseUrl</c> resource, then one <c>GET</c> of a package that does not exist
/// under it. 2xx or 404 means the credential reaches the registrations (Readable). The deadline, a transport failure,
/// a 5xx or a 429 on either request means the feed did not answer (Unreachable); every other outcome, 401 and 403
/// included, is Unreadable. Both failures carry the failing status and a one-line reason. The check owns its single
/// <see cref="ProbeTimeout"/> deadline and its client carries no retries.
/// </summary>
internal sealed class PackageSourceProber(PackageSourceUpstreamClient upstreamClient, TimeProvider timeProvider)
    : IPackageSourceProber
{
    /// <summary>Name of the HTTP client the check uses; it has no resilience handler.</summary>
    internal const string HttpClientName = "PackageSourceProbe";

    /// <summary>How long one probe (both requests) may take; the only deadline on a check.</summary>
    internal static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(15);

    /// <summary>The largest service index read; a NuGet v3 index is a few kilobytes.</summary>
    internal const int MaxServiceIndexBytes = 1024 * 1024;

    internal const string NotAServiceIndexReason = "not a NuGet v3 service index";

    private const int MaxReasonLength = 300;
    private const string RegistrationsBaseUrlType = "RegistrationsBaseUrl";
    private const string NonexistentPackagePath = "foundry.probe.nonexistent/index.json";

    public async Task<PackageSourceCheckResult> ProbeAsync(
        Uri serviceIndexUrl,
        UpstreamCredential? credential,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = new(ProbeTimeout, timeProvider);
        using CancellationTokenSource linked =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);

        try
        {
            return await ProbeCoreAsync(serviceIndexUrl, credential, linked.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unreachable(httpStatus: null, "probe timed out");
        }
    }

    private async Task<PackageSourceCheckResult> ProbeCoreAsync(
        Uri serviceIndexUrl,
        UpstreamCredential? credential,
        CancellationToken cancellationToken)
    {
        Result<HttpResponseMessage> indexResult = await upstreamClient.SendAsync(
            serviceIndexUrl,
            UpstreamMethod.Get,
            serviceIndexUrl,
            credential,
            cancellationToken);

        if (indexResult is Result<HttpResponseMessage>.Failure indexFailure)
        {
            return Unreachable(httpStatus: null, $"service index request failed: {indexFailure.Error.Message}");
        }

        Uri lookupUrl;
        using (HttpResponseMessage index = ((Result<HttpResponseMessage>.Success)indexResult).Value)
        {
            int indexStatus = (int)index.StatusCode;
            if (!index.IsSuccessStatusCode)
            {
                return Failed(indexStatus, $"service index returned {indexStatus}");
            }

            if (await ReadRegistrationsBaseUrlAsync(index.Content, cancellationToken) is not { } found)
            {
                return Unreadable(indexStatus, NotAServiceIndexReason);
            }

            lookupUrl = new Uri($"{found.AbsoluteUri.TrimEnd('/')}/{NonexistentPackagePath}");
        }

        Result<HttpResponseMessage> lookupResult = await upstreamClient.SendAsync(
            serviceIndexUrl,
            UpstreamMethod.Get,
            lookupUrl,
            credential,
            cancellationToken);

        if (lookupResult is Result<HttpResponseMessage>.Failure lookupFailure)
        {
            return Unreachable(httpStatus: null, $"registration lookup failed: {lookupFailure.Error.Message}");
        }

        using HttpResponseMessage lookup = ((Result<HttpResponseMessage>.Success)lookupResult).Value;
        int lookupStatus = (int)lookup.StatusCode;

        return lookup.IsSuccessStatusCode || lookup.StatusCode == HttpStatusCode.NotFound
            ? new PackageSourceVerdict.Readable()
            : Failed(lookupStatus, $"registration lookup returned {lookupStatus}");
    }

    /// <summary>
    /// The <c>@id</c> of the first <c>resources</c> entry whose <c>@type</c> starts with <c>RegistrationsBaseUrl</c>,
    /// or null when the body is not such an index.
    /// </summary>
    private static async Task<Uri?> ReadRegistrationsBaseUrlAsync(HttpContent content, CancellationToken cancellationToken)
    {
        byte[]? body = await ReadBoundedAsync(content, cancellationToken);
        if (body is null)
        {
            return null;
        }

        try
        {
            using JsonDocument document = JsonDocument.Parse(body);

            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("resources", out JsonElement resources)
                || resources.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            foreach (JsonElement resource in resources.EnumerateArray())
            {
                if (resource.ValueKind == JsonValueKind.Object
                    && resource.TryGetProperty("@type", out JsonElement type)
                    && type.ValueKind == JsonValueKind.String
                    && type.GetString()!.StartsWith(RegistrationsBaseUrlType, StringComparison.Ordinal)
                    && resource.TryGetProperty("@id", out JsonElement id)
                    && id.ValueKind == JsonValueKind.String
                    && Uri.TryCreate(id.GetString(), UriKind.Absolute, out Uri? baseUrl)
                    && baseUrl.Scheme is ("http" or "https"))
                {
                    return baseUrl;
                }
            }

            return null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadBoundedAsync(HttpContent content, CancellationToken cancellationToken)
    {
        await using Stream stream = await content.ReadAsStreamAsync(cancellationToken);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxServiceIndexBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        return buffer.ToArray();
    }

    /// <summary>A failing status: Unreachable for a 5xx or a 429, which a feed answers when it is down or busy.</summary>
    private static PackageSourceCheckResult Failed(int httpStatus, string reason) =>
        httpStatus is >= 500 or (int)HttpStatusCode.TooManyRequests
            ? Unreachable(httpStatus, reason)
            : Unreadable(httpStatus, reason);

    private static PackageSourceCheckResult.Unreachable Unreachable(int? httpStatus, string reason) =>
        new(httpStatus, OneLine(reason));

    private static PackageSourceVerdict.Unreadable Unreadable(int? httpStatus, string reason) =>
        new(httpStatus, OneLine(reason));

    private static string OneLine(string reason)
    {
        string oneLine = reason.ReplaceLineEndings(" ").Trim();
        return oneLine.Length <= MaxReasonLength ? oneLine : oneLine[..MaxReasonLength];
    }
}
