using System.Globalization;
using System.Net;
using System.Net.Http.Headers;

using Foundry.Modules.Monitoring.Contracts;

namespace Foundry.Modules.Monitoring.Features.Providers.IssueImages;

/// <summary>
/// Downloads one review image. The client this class is built with must not follow redirects itself: this class follows
/// them so the credential reaches only the host the provider named. Each download is one attempt under one deadline,
/// with no retry: a missing image never blocks a run, it is only named in the prompt.
/// </summary>
internal sealed class IssueImageDownloader(HttpClient httpClient)
{
    internal const long MaxImageBytes = 10L * 1024 * 1024;
    internal static readonly TimeSpan Deadline = TimeSpan.FromSeconds(30);
    private const int MaxRedirects = 5;

    private static readonly Dictionary<string, IssueImageFormat> FormatsByMediaType = new(StringComparer.OrdinalIgnoreCase)
    {
        ["image/png"] = IssueImageFormat.Png,
        ["image/jpeg"] = IssueImageFormat.Jpeg,
        ["image/gif"] = IssueImageFormat.Gif,
        ["image/webp"] = IssueImageFormat.Webp,
    };

    public async Task<IssueImageDownload> DownloadAsync(
        string link,
        IssueImageRequest request,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(Deadline);

        try
        {
            return await FollowAsync(link, request, deadline.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new IssueImageDownload.Failed(
                link,
                string.Create(CultureInfo.InvariantCulture, $"no answer within {Deadline.TotalSeconds:0} seconds"));
        }
        catch (HttpRequestException ex)
        {
            return new IssueImageDownload.Failed(link, $"the request failed ({ex.HttpRequestError})");
        }
    }

    private async Task<IssueImageDownload> FollowAsync(string link, IssueImageRequest request, CancellationToken cancellationToken)
    {
        Uri url = request.Url;

        for (int redirects = 0; ; redirects++)
        {
            // The credential belongs to the host the provider named, never to a host a redirect points at.
            IssueImageCredential? credential = string.Equals(url.Host, request.Url.Host, StringComparison.OrdinalIgnoreCase)
                && url.Port == request.Url.Port
                && url.Scheme == request.Url.Scheme
                    ? request.Credential
                    : null;

            using HttpRequestMessage message = new(HttpMethod.Get, url);
            message.Headers.UserAgent.Add(new ProductInfoHeaderValue("Foundry", null));
            if (credential is not null)
            {
                message.Headers.TryAddWithoutValidation(credential.HeaderName, credential.HeaderValue);
            }

            using HttpResponseMessage response = await httpClient.SendAsync(
                message, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (IsRedirect(response.StatusCode))
            {
                if (redirects >= MaxRedirects || response.Headers.Location is not { } location)
                {
                    return new IssueImageDownload.Failed(link, "too many redirects");
                }

                Uri next = location.IsAbsoluteUri ? location : new Uri(url, location);
                if (next.Scheme != Uri.UriSchemeHttps && next.Scheme != url.Scheme)
                {
                    return new IssueImageDownload.Failed(link, "redirected to an insecure URL");
                }

                url = next;
                continue;
            }

            return await ReadAsync(link, response, cancellationToken);
        }
    }

    private static async Task<IssueImageDownload> ReadAsync(
        string link,
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (!response.IsSuccessStatusCode)
        {
            return new IssueImageDownload.Failed(
                link,
                string.Create(CultureInfo.InvariantCulture, $"the provider answered HTTP {(int)response.StatusCode}"));
        }

        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is null || !FormatsByMediaType.TryGetValue(mediaType, out IssueImageFormat format))
        {
            return new IssueImageDownload.Failed(link, $"not a png, jpeg, gif or webp image (content type {mediaType ?? "none"})");
        }

        if (response.Content.Headers.ContentLength > MaxImageBytes)
        {
            return TooLarge(link);
        }

        await using Stream body = await response.Content.ReadAsStreamAsync(cancellationToken);
        using MemoryStream buffer = new();
        byte[] chunk = new byte[81_920];
        int read;
        while ((read = await body.ReadAsync(chunk, cancellationToken)) > 0)
        {
            if (buffer.Length + read > MaxImageBytes)
            {
                return TooLarge(link);
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read), cancellationToken);
        }

        return new IssueImageDownload.Downloaded(link, format, buffer.ToArray());
    }

    private static IssueImageDownload.Failed TooLarge(string link) => new(link, "larger than 10 MB");

    private static bool IsRedirect(HttpStatusCode status) =>
        status is HttpStatusCode.MovedPermanently or HttpStatusCode.Found or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;
}
