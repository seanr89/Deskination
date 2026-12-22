using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace BookingApi.Endpoints;

public static class PaginationHelper
{
    public const int DefaultBookingsLimit = 100;
    public const int DefaultUsersLimit = 100;
    public const int DefaultDesksLimit = 200;
    public const int MaxPageSize = 500;
    public const int MaxDeskSearchScanLimit = 2000;

    public const string TotalCountHeader = "X-Total-Count";
    public const string HasMoreHeader = "X-Has-More";
    public const string NextCursorHeader = "X-Next-Cursor";

    private static readonly JsonSerializerOptions CursorJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public sealed record BookingCursor(string Date, string CreatedAt, string Id);

    public static bool TryValidateLimitAndOffset(
        int? limit,
        int? offset,
        int defaultLimit,
        out int effectiveLimit,
        out int effectiveOffset,
        out IResult? errorResult)
    {
        if (limit.HasValue && limit.Value <= 0)
        {
            effectiveLimit = 0;
            effectiveOffset = 0;
            errorResult = Results.BadRequest(new { message = "limit must be a positive integer." });
            return false;
        }

        if (offset.HasValue && offset.Value < 0)
        {
            effectiveLimit = 0;
            effectiveOffset = 0;
            errorResult = Results.BadRequest(new { message = "offset must be zero or a positive integer." });
            return false;
        }

        effectiveLimit = Math.Min(limit ?? defaultLimit, MaxPageSize);
        effectiveOffset = offset ?? 0;
        errorResult = null;
        return true;
    }

    public static string EncodeBookingCursor(BookingCursor cursor)
    {
        var json = JsonSerializer.Serialize(cursor, CursorJsonOptions);
        var bytes = Encoding.UTF8.GetBytes(json);
        return Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
    }

    public static bool TryDecodeBookingCursor(string rawCursor, out BookingCursor? cursor)
    {
        cursor = null;
        if (string.IsNullOrWhiteSpace(rawCursor))
        {
            return false;
        }

        try
        {
            var base64 = rawCursor.Trim()
                .Replace('-', '+')
                .Replace('_', '/');

            switch (base64.Length % 4)
            {
                case 2:
                    base64 += "==";
                    break;
                case 3:
                    base64 += "=";
                    break;
                case 1:
                    return false;
            }

            var bytes = Convert.FromBase64String(base64);
            var json = Encoding.UTF8.GetString(bytes);
            var decoded = JsonSerializer.Deserialize<BookingCursor>(json, CursorJsonOptions);
            if (decoded is null ||
                string.IsNullOrWhiteSpace(decoded.Date) ||
                string.IsNullOrWhiteSpace(decoded.CreatedAt) ||
                string.IsNullOrWhiteSpace(decoded.Id))
            {
                return false;
            }

            cursor = decoded;
            return true;
        }
        catch (Exception ex) when (ex is FormatException or JsonException or DecoderFallbackException)
        {
            return false;
        }
    }

    public static void ApplyPaginationHeaders(
        HttpResponse response,
        int totalCount,
        bool hasMore,
        string? nextCursor = null)
    {
        response.Headers[TotalCountHeader] = totalCount.ToString(CultureInfo.InvariantCulture);
        response.Headers[HasMoreHeader] = hasMore ? "true" : "false";

        if (hasMore && !string.IsNullOrWhiteSpace(nextCursor))
        {
            response.Headers[NextCursorHeader] = nextCursor;
        }
        else
        {
            response.Headers.Remove(NextCursorHeader);
        }
    }
}
