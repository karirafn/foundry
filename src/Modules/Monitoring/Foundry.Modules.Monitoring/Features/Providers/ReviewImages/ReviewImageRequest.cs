namespace Foundry.Modules.Monitoring.Features.Providers.ReviewImages;

/// <summary>
/// How a provider fetches one of its own uploads: the URL to request and the credential header it sends. The header
/// goes only to <see cref="Url"/>'s host; a redirect to any other host is followed without it.
/// </summary>
internal sealed record ReviewImageRequest(Uri Url, ReviewImageCredential? Credential);

/// <summary>A credential sent as one request header, e.g. <c>Authorization: Bearer …</c> or <c>PRIVATE-TOKEN: …</c>.</summary>
internal sealed record ReviewImageCredential(string HeaderName, string HeaderValue);
