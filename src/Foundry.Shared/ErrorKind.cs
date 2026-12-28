namespace Foundry.Shared;

public enum ErrorKind
{
    Unknown,
    NotFound,

    /// <summary>The provider refused the request's credentials (HTTP 401).</summary>
    Unauthorized,

    /// <summary>The provider answered HTTP 429, a 5xx, or a rate-limited 403; the same request may succeed later.</summary>
    Transient,
}
