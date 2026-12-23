using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Net.Http.Headers;

namespace BookingApi.Endpoints;

/// <summary>
/// Helpers for HTTP conditional GET (<c>ETag</c> / <c>If-None-Match</c> → <c>304 Not Modified</c>)
/// and authenticated private caching headers on mostly-static reference endpoints.
/// </summary>
public static class HttpCachingHelper
{
    public const string ETagHeader = "ETag";
    public const string ReferenceDataCacheControl = "private, no-cache";

    private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase
    };

    /// <summary>
    /// Computes a deterministic strong ETag from a response payload and optional metadata suffix.
    /// </summary>
    public static EntityTagHeaderValue ComputeETag<T>(T payload, string? metadataSuffix = null)
    {
        var payloadBytes = JsonSerializer.SerializeToUtf8Bytes(payload, CanonicalJsonOptions);
        byte[] hash;

        if (string.IsNullOrEmpty(metadataSuffix))
        {
            hash = SHA256.HashData(payloadBytes);
        }
        else
        {
            var suffixBytes = Encoding.UTF8.GetBytes(metadataSuffix);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            sha.AppendData(payloadBytes);
            sha.AppendData(suffixBytes);
            hash = sha.GetHashAndReset();
        }

        var tagValue = $"\"{Convert.ToHexString(hash.AsSpan(0, 16)).ToLowerInvariant()}\"";
        return new EntityTagHeaderValue(tagValue);
    }

    /// <summary>
    /// Applies <c>ETag</c>, <c>Cache-Control</c>, and <c>Vary</c> headers and returns
    /// <c>304 Not Modified</c> when the client's <c>If-None-Match</c> header matches the computed ETag.
    /// </summary>
    public static IResult OkOrNotModified<T>(
        HttpRequest request,
        HttpResponse response,
        T payload,
        string? metadataSuffix = null)
    {
        var etag = ComputeETag(payload, metadataSuffix);

        response.Headers.ETag = etag.ToString();
        response.Headers.CacheControl = ReferenceDataCacheControl;
        response.Headers.AppendCommaSeparatedValues(HeaderNames.Vary, HeaderNames.AcceptEncoding, HeaderNames.Authorization);

        var ifNoneMatch = request.GetTypedHeaders().IfNoneMatch;
        if (ifNoneMatch is { Count: > 0 } &&
            ifNoneMatch.Any(candidate =>
                candidate.Equals(EntityTagHeaderValue.Any) ||
                candidate.Compare(etag, useStrongComparison: false)))
        {
            return Results.StatusCode(StatusCodes.Status304NotModified);
        }

        return Results.Ok(payload);
    }
}
