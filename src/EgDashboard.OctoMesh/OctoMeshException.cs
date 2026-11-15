using System.Net;

namespace EgDashboard.OctoMesh;

public enum OctoMeshErrorKind
{
    /// <summary>OctoMesh could not be reached (DNS, connection, timeout).</summary>
    Unreachable,

    /// <summary>No token: wrong client, secret, scope or tenant (token endpoint said no).</summary>
    Authentication,

    /// <summary>The token was rejected or lacks a role (HTTP 401/403 from GraphQL).</summary>
    Authorization,

    /// <summary>Other HTTP error status.</summary>
    Http,

    /// <summary>GraphQL answered (often with HTTP 200) but reported errors.</summary>
    GraphQl,

    /// <summary>The response could not be understood.</summary>
    InvalidResponse,

    /// <summary>The client refused to send the document (not a read-only query).</summary>
    Rejected,
}

/// <summary>
/// Any failure talking to OctoMesh. The message is safe to log and to show: it never contains
/// the token or the client secret.
/// </summary>
public sealed class OctoMeshException : Exception
{
    public OctoMeshException(OctoMeshErrorKind kind, string message, Exception? inner = null)
        : base(message, inner)
    {
        Kind = kind;
    }

    public OctoMeshErrorKind Kind { get; }

    public HttpStatusCode? StatusCode { get; init; }

    /// <summary>GraphQL error code from <c>extensions.code</c>, e.g. ASSET1004.</summary>
    public string? ErrorCode { get; init; }

    /// <summary>Which call failed, e.g. "token" or the GraphQL operation name.</summary>
    public string? Operation { get; init; }
}
