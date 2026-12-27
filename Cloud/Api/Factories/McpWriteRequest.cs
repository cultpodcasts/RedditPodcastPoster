using System.Security.Cryptography;
using System.Text;
using Microsoft.Azure.Functions.Worker.Http;

namespace Api.Factories;

/// <summary>The two headers the api Worker adds to an agent's write (#2200).</summary>
public static class McpWriteRequest
{
    public const string ProofHeader = "x-mcp-write-proof";
    public const string AuditIdHeader = "x-mcp-audit-id";
    private const string Off = "off";
    private const int MaxAuditIdLength = 128;

    /// <summary>
    /// True when the request carries exactly the configured proof. Compared as digests, in constant time; an unset,
    /// empty or <c>off</c> setting matches nothing.
    /// </summary>
    public static bool HasProof(HttpRequestData request, string? expected) =>
        !string.IsNullOrWhiteSpace(expected) &&
        !string.Equals(expected, Off, StringComparison.OrdinalIgnoreCase) &&
        Single(request, ProofHeader) is { } sent &&
        CryptographicOperations.FixedTimeEquals(Digest(sent), Digest(expected));

    /// <summary>The Worker's audit id, or null when there is none or it is too long to keep.</summary>
    public static string? AuditId(HttpRequestData request) =>
        Single(request, AuditIdHeader) is { Length: > 0 and <= MaxAuditIdLength } id ? id : null;

    private static string? Single(HttpRequestData request, string header) =>
        request.Headers.TryGetValues(header, out var values) && values.ToArray() is [var value] ? value : null;

    private static byte[] Digest(string value) => SHA256.HashData(Encoding.UTF8.GetBytes(value));
}
