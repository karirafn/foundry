using System.Net;
using System.Net.Http.Headers;
using System.Text;

using Foundry.Modules.Monitoring.Contracts;
using Foundry.Modules.Monitoring.Domain.Entities;
using Foundry.Modules.Monitoring.Domain.ValueObjects;
using Foundry.Modules.Monitoring.Features.CredentialResolution;
using Foundry.Modules.Monitoring.Features.PackageSources;
using Foundry.Modules.Workers.Contracts;
using Foundry.Modules.Workers.Contracts.Queries;
using Foundry.Shared;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Foundry.Modules.Monitoring.Features.PackageSourceProxy;

/// <summary>
/// The Package Source Proxy (ADR 0112): serves a live run's read-only requests for a Package Source its repository
/// declares, forwarding them upstream with Foundry's credential. The worker presents its Run Source Token as the Basic
/// password; NuGet sends it only after a Basic challenge, so a request without credentials gets one.
/// </summary>
internal static class ProxyPackageSourceRequest
{
    internal const string Realm = "foundry-package-sources";

    internal const string ChallengeHeader = $"Basic realm=\"{Realm}\"";

    /// <summary>The upstream response headers passed through to the worker; everything else stays upstream.</summary>
    private static readonly string[] ForwardedResponseHeaders =
    [
        HeaderNames.CacheControl,
        HeaderNames.ContentDisposition,
        HeaderNames.ContentEncoding,
        HeaderNames.ContentType,
        HeaderNames.ETag,
        HeaderNames.Expires,
        HeaderNames.LastModified,
    ];

    internal sealed class Handler(
        DbContext dbContext,
        IRunSourceTokenQueries tokenQueries,
        ICredentialResolver credentialResolver,
        Forwarder forwarder,
        IOptions<PackageSourceProxyOptions> options,
        ILogger<Handler> logger)
    {
        public async Task HandleAsync(HttpContext context, Guid sourceId, CancellationToken cancellationToken)
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            UpstreamMethod? method = MethodOf(request.Method);
            if (method is not { } upstreamMethod)
            {
                response.StatusCode = StatusCodes.Status405MethodNotAllowed;
                response.Headers.Allow = "GET, HEAD";
                return;
            }

            if (RunSourceTokenOf(request) is not { } token)
            {
                Challenge(response);
                return;
            }

            Guid? runRepositoryId = await tokenQueries.FindLiveRunRepositoryAsync(RunSourceTokenHash.Of(token), cancellationToken);
            if (runRepositoryId is not { } repositoryId)
            {
                Challenge(response);
                return;
            }

            PackageSourceId packageSourceId = PackageSourceId.From(sourceId);
            MonitoredRepositoryId monitoredRepositoryId = MonitoredRepositoryId.From(repositoryId);
            PackageSource? source = await dbContext.Set<PackageSource>()
                .AsNoTracking()
                .SingleOrDefaultAsync(s => s.Id == packageSourceId, cancellationToken);
            MonitoredRepository? repository = await dbContext.Set<MonitoredRepository>()
                .AsNoTracking()
                .SingleOrDefaultAsync(r => r.Id == monitoredRepositoryId, cancellationToken);

            if (source is null || repository is null || !Declares(repository, source))
            {
                Challenge(response);
                return;
            }

            ProxiedPackageSource proxied = new(packageSourceId, source.ServiceIndexUrl, options.Value.WorkerBaseUrl);
            string below = BelowSourceId(request.Path, sourceId);
            if (proxied.UpstreamUrlFor(below, request.QueryString.ToUriComponent()) is not { } proxiedRequest)
            {
                response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            SourceReadCredential readCredential = await CredentialForAsync(source, repository, cancellationToken);
            if (readCredential is not SourceReadCredential.Send { Upstream: var credential })
            {
                // The operator chose this credential; falling back would send one they did not.
                logger.LogWarning("Package source {Url} has a registered credential that cannot be used.", source.ServiceIndexUrl);
                await BadGatewayAsync(response, $"The registered credential for the package source {source.ServiceIndexUrl} cannot be used; replace it in Settings.", cancellationToken);
                return;
            }

            await forwarder.ForwardAsync(
                response,
                proxied,
                source.ServiceIndexUrl,
                upstreamMethod,
                proxiedRequest,
                credential,
                cancellationToken);
        }

        /// <summary>The credential the probe uses for <paramref name="repository"/>: the registered one first, then its account.</summary>
        private async Task<SourceReadCredential> CredentialForAsync(
            PackageSource source,
            MonitoredRepository repository,
            CancellationToken cancellationToken)
        {
            if (PackageSourceAccess.RegisteredFor(source) is { } registered)
            {
                return registered;
            }

            Credential? account = PackageSourceAccess.UsesAccount(source.ServiceIndexUrl, repository.Host)
                ? await credentialResolver.ResolveAsync(repository.Host, repository.Slug, cancellationToken)
                : null;
            return account?.TokenUsability is TokenUsability.Usable usable
                ? PackageSourceAccess.Resolve(source, source.ServiceIndexUrl, repository.Host, account, usable.Token)
                : new SourceReadCredential.Send(new ProbeCredential.Anonymous(), Version: 0, Upstream: null);
        }
    }

    /// <summary>
    /// Sends an allowed proxied request upstream and relays the answer. The upstream is sent each request once, with no
    /// HTTP retries or circuit breaker: NuGet in the worker retries.
    /// </summary>
    internal sealed class Forwarder(
        PackageSourceUpstreamClient upstreamClient,
        TimeProvider timeProvider,
        ILogger<Forwarder> logger)
    {
        /// <summary>
        /// Every upstream send and body read up to the relayed response's headers shares one
        /// <see cref="PackageSourceProxyOptions.UpstreamTimeout"/> deadline; once the headers are relayed, the body
        /// streams under <paramref name="requestAborted"/> only.
        /// </summary>
        public async Task ForwardAsync(
            HttpResponse response,
            ProxiedPackageSource proxied,
            Uri serviceIndexUrl,
            UpstreamMethod upstreamMethod,
            ProxiedRequest proxiedRequest,
            UpstreamCredential? credential,
            CancellationToken requestAborted)
        {
            using CancellationTokenSource deadline = new(PackageSourceProxyOptions.UpstreamTimeout, timeProvider);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, deadline.Token);

            try
            {
                await ForwardCoreAsync(
                    response,
                    proxied,
                    serviceIndexUrl,
                    upstreamMethod,
                    proxiedRequest,
                    credential,
                    linked.Token,
                    requestAborted);
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested
                && !requestAborted.IsCancellationRequested
                && !response.HasStarted)
            {
                logger.LogWarning(
                    "Package source proxy timed out after {Timeout} reading {Url}.",
                    PackageSourceProxyOptions.UpstreamTimeout,
                    serviceIndexUrl);
                response.Clear();
                await BadGatewayAsync(response, $"The package source {serviceIndexUrl} timed out.", requestAborted);
            }
        }

        private async Task ForwardCoreAsync(
            HttpResponse response,
            ProxiedPackageSource proxied,
            Uri serviceIndexUrl,
            UpstreamMethod upstreamMethod,
            ProxiedRequest proxiedRequest,
            UpstreamCredential? credential,
            CancellationToken deadline,
            CancellationToken requestAborted)
        {
            if (proxiedRequest is ProxiedRequest.GroupFeedDownload download
                && !await ConfirmDownloadAsync(proxied, serviceIndexUrl, download, credential, response, deadline, requestAborted))
            {
                return;
            }

            Result<HttpResponseMessage> sent = await upstreamClient.SendAsync(
                serviceIndexUrl,
                upstreamMethod,
                proxiedRequest.Url,
                credential,
                deadline);

            if (sent is Result<HttpResponseMessage>.Failure failure)
            {
                logger.LogWarning(
                    "Package source proxy could not reach {Url}: {Reason}",
                    serviceIndexUrl,
                    failure.Error.Message);
                await BadGatewayAsync(response, $"Foundry could not reach the package source {serviceIndexUrl}.", requestAborted);
                return;
            }

            using HttpResponseMessage upstream = ((Result<HttpResponseMessage>.Success)sent).Value;

            if (upstream.StatusCode == HttpStatusCode.Unauthorized)
            {
                // Passed through, an upstream 401 would read to NuGet as a challenge to the worker's own credentials.
                logger.LogWarning("Package source {Url} refused Foundry's credential.", serviceIndexUrl);
                await BadGatewayAsync(response, $"The package source {serviceIndexUrl} refused Foundry's credential.", requestAborted);
                return;
            }

            await RelayAsync(upstream, proxied, serviceIndexUrl, upstreamMethod, response, deadline, requestAborted);
        }

        /// <summary>
        /// Whether the group feed's registration index lists <paramref name="download"/>; when it does not, or cannot be
        /// read, the refusal is already written to <paramref name="response"/>.
        /// </summary>
        private async Task<bool> ConfirmDownloadAsync(
            ProxiedPackageSource proxied,
            Uri serviceIndexUrl,
            ProxiedRequest.GroupFeedDownload download,
            UpstreamCredential? credential,
            HttpResponse response,
            CancellationToken deadline,
            CancellationToken requestAborted)
        {
            DownloadConfirmation confirmation = await GroupFeedDownloadConfirmation.ConfirmAsync(
                upstreamClient,
                proxied,
                serviceIndexUrl,
                download,
                credential,
                deadline);

            switch (confirmation)
            {
                case DownloadConfirmation.Listed:
                    return true;
                case DownloadConfirmation.CredentialRefused:
                    logger.LogWarning("Package source {Url} refused Foundry's credential.", serviceIndexUrl);
                    await BadGatewayAsync(response, $"The package source {serviceIndexUrl} refused Foundry's credential.", requestAborted);
                    return false;
                case DownloadConfirmation.Unreadable { Reason: var reason }:
                    logger.LogWarning(
                        "Package source proxy could not read the registration of {PackageId} from {Url}: {Reason}",
                        download.PackageId,
                        serviceIndexUrl,
                        reason);
                    await BadGatewayAsync(
                        response,
                        $"Foundry could not read the package source {serviceIndexUrl} to confirm a download of {download.PackageId}.",
                        requestAborted);
                    return false;
                case DownloadConfirmation.NotListed:
                    response.StatusCode = StatusCodes.Status404NotFound;
                    return false;
                default:
                    throw new System.Diagnostics.UnreachableException($"Unhandled download confirmation {confirmation}.");
            }
        }

        /// <summary>
        /// Relays <paramref name="upstream"/>. A JSON body to rewrite is read under <paramref name="deadline"/> before the
        /// response starts; everything written to <paramref name="response"/> runs under
        /// <paramref name="requestAborted"/> only, so a body still streaming when the deadline passes is delivered.
        /// </summary>
        private async Task RelayAsync(
            HttpResponseMessage upstream,
            ProxiedPackageSource proxied,
            Uri serviceIndexUrl,
            UpstreamMethod method,
            HttpResponse response,
            CancellationToken deadline,
            CancellationToken requestAborted)
        {
            if (method == UpstreamMethod.Head)
            {
                RelayStatusAndHeaders(upstream, response);
                return;
            }

            await using Stream stream = await upstream.Content.ReadAsStreamAsync(deadline);

            if (!IsRewritableJson(upstream.Content.Headers))
            {
                RelayStatusAndHeaders(upstream, response);
                await stream.CopyToAsync(response.Body, requestAborted);
                return;
            }

            byte[] head;
            bool complete;
            try
            {
                (head, complete) = await ReadBoundedAsync(stream, deadline);
            }
            catch (IOException ex)
            {
                logger.LogWarning("Package source proxy could not read a response from {Url}: {Reason}", serviceIndexUrl, ex.Message);
                await BadGatewayAsync(response, $"Foundry could not reach the package source {serviceIndexUrl}.", requestAborted);
                return;
            }

            RelayStatusAndHeaders(upstream, response);
            if (complete)
            {
                byte[] rewritten = proxied.RewriteJson(head) ?? head;
                response.ContentLength = rewritten.Length;
                await response.Body.WriteAsync(rewritten, requestAborted);
                return;
            }

            // Too large to rewrite: what was read goes out first, and the rest streams as it came.
            await response.Body.WriteAsync(head, requestAborted);
            await stream.CopyToAsync(response.Body, requestAborted);
        }

        private static void RelayStatusAndHeaders(HttpResponseMessage upstream, HttpResponse response)
        {
            response.StatusCode = (int)upstream.StatusCode;
            foreach (string name in ForwardedResponseHeaders)
            {
                if (upstream.Headers.TryGetValues(name, out IEnumerable<string>? values)
                    || upstream.Content.Headers.TryGetValues(name, out values))
                {
                    response.Headers[name] = values.ToArray();
                }
            }

            // A rewritten body has a new length; any other body keeps the upstream one.
            if (upstream.Content.Headers.ContentLength is { } length && !IsRewritableJson(upstream.Content.Headers))
            {
                response.ContentLength = length;
            }
        }
    }

    private static async Task BadGatewayAsync(HttpResponse response, string message, CancellationToken cancellationToken)
    {
        response.StatusCode = StatusCodes.Status502BadGateway;
        response.ContentType = "text/plain; charset=utf-8";
        await response.WriteAsync(message + "\n", cancellationToken);
    }

    internal static class Endpoint
    {
        public static void Map(IEndpointRouteBuilder routes)
        {
            routes.Map(PackageSourceProxyOptions.PathPrefix + "/{sourceId:guid}/{**upstreamPath}", static (
                    HttpContext context,
                    Guid sourceId,
                    Handler handler,
                    CancellationToken cancellationToken) => handler.HandleAsync(context, sourceId, cancellationToken))
                .AllowAnonymous()
                .ExcludeFromDescription();
        }
    }

    /// <summary>
    /// Reads <paramref name="stream"/> up to <see cref="MonitoringModule.MaxResponseContentBufferSize"/>: the bytes
    /// read, and whether that was the whole body.
    /// </summary>
    internal static async Task<(byte[] Head, bool Complete)> ReadBoundedAsync(Stream stream, CancellationToken cancellationToken)
    {
        using MemoryStream buffer = new();
        byte[] chunk = new byte[81920];
        int read;

        while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
        {
            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
            if (buffer.Length > MonitoringModule.MaxResponseContentBufferSize)
            {
                return (buffer.ToArray(), false);
            }
        }

        return (buffer.ToArray(), true);
    }

    private static UpstreamMethod? MethodOf(string method) =>
        HttpMethods.IsGet(method) ? UpstreamMethod.Get
        : HttpMethods.IsHead(method) ? UpstreamMethod.Head
        : null;

    private static void Challenge(HttpResponse response)
    {
        response.StatusCode = StatusCodes.Status401Unauthorized;
        response.Headers.WWWAuthenticate = ChallengeHeader;
    }

    /// <summary>The Basic password of the request, which is the Run Source Token; the username is ignored.</summary>
    private static string? RunSourceTokenOf(HttpRequest request)
    {
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out AuthenticationHeaderValue? header)
            || !string.Equals(header.Scheme, "Basic", StringComparison.OrdinalIgnoreCase)
            || header.Parameter is not { } encoded)
        {
            return null;
        }

        string decoded;
        try
        {
            decoded = Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }
        catch (FormatException)
        {
            return null;
        }

        int separator = decoded.IndexOf(':', StringComparison.Ordinal);
        string password = separator < 0 ? string.Empty : decoded[(separator + 1)..];
        return password.Length == 0 ? null : password;
    }

    private static bool Declares(MonitoredRepository repository, PackageSource source) =>
        repository.DeclaredPackageSources.Any(declared =>
            string.Equals(declared.ServiceIndexUrl.AbsoluteUri, source.ServiceIndexUrl.AbsoluteUri, StringComparison.Ordinal));

    /// <summary>The escaped request path below <c>/package-sources/&lt;sourceId&gt;</c>, starting with <c>/</c>.</summary>
    private static string BelowSourceId(PathString path, Guid sourceId)
    {
        path.StartsWithSegments($"{PackageSourceProxyOptions.PathPrefix}/{sourceId}", StringComparison.OrdinalIgnoreCase, out PathString remaining);
        return remaining.HasValue ? remaining.ToUriComponent() : "/";
    }

    private static bool IsRewritableJson(HttpContentHeaders headers)
    {
        if (headers.ContentEncoding.Count > 0 || headers.ContentType?.MediaType is not { } mediaType)
        {
            return false;
        }

        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase)
            || mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }
}
