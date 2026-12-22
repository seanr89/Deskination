namespace BookingApi.Endpoints;

public static class SearchQueryHelper
{
    public static string EscapeLikePattern(string input) =>
        input
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal);

    public static string BuildContainsLikePattern(string input) =>
        $"%{EscapeLikePattern(input)}%";
}
