using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace BookingApi.Auth;

public static class RateLimitPolicies
{
    public const string BookingMutations = "BookingMutations";
    public const string SearchQueries = "SearchQueries";
}

public static class RateLimitingExtensions
{
    private const int DefaultGlobalPermitLimit = 300;
    private const int DefaultBookingMutationsPermitLimit = 30;
    private const int DefaultSearchQueriesPermitLimit = 120;
    private const int DefaultWindowSeconds = 60;

    public static IServiceCollection AddDeskinationRateLimiting(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var globalPermitLimit = ResolvePositiveInt(
            configuration,
            "RateLimiting:Global:PermitLimit",
            DefaultGlobalPermitLimit);
        var globalWindow = TimeSpan.FromSeconds(ResolvePositiveInt(
            configuration,
            "RateLimiting:Global:WindowSeconds",
            DefaultWindowSeconds));

        var mutationPermitLimit = ResolvePositiveInt(
            configuration,
            "RateLimiting:BookingMutations:PermitLimit",
            DefaultBookingMutationsPermitLimit);
        var mutationWindow = TimeSpan.FromSeconds(ResolvePositiveInt(
            configuration,
            "RateLimiting:BookingMutations:WindowSeconds",
            DefaultWindowSeconds));

        var searchPermitLimit = ResolvePositiveInt(
            configuration,
            "RateLimiting:SearchQueries:PermitLimit",
            DefaultSearchQueriesPermitLimit);
        var searchWindow = TimeSpan.FromSeconds(ResolvePositiveInt(
            configuration,
            "RateLimiting:SearchQueries:WindowSeconds",
            DefaultWindowSeconds));

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

            options.OnRejected = async (context, cancellationToken) =>
            {
                context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;

                var retryAfterSeconds = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
                    ? Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds))
                    : DefaultWindowSeconds;

                context.HttpContext.Response.Headers.RetryAfter =
                    retryAfterSeconds.ToString(CultureInfo.InvariantCulture);

                await context.HttpContext.Response.WriteAsJsonAsync(
                    new { message = "Too many requests. Please try again later." },
                    cancellationToken);
            };

            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"global:{ResolveCallerPartitionKey(httpContext)}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = globalPermitLimit,
                        Window = globalWindow,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));

            options.AddPolicy(RateLimitPolicies.BookingMutations, httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"mutations:{ResolveCallerPartitionKey(httpContext)}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = mutationPermitLimit,
                        Window = mutationWindow,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));

            options.AddPolicy(RateLimitPolicies.SearchQueries, httpContext =>
                RateLimitPartition.GetFixedWindowLimiter(
                    partitionKey: $"search:{ResolveCallerPartitionKey(httpContext)}",
                    factory: _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = searchPermitLimit,
                        Window = searchWindow,
                        QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
        });

        return services;
    }

    public static string ResolveCallerPartitionKey(HttpContext context)
    {
        if (context.User.Identity?.IsAuthenticated == true)
        {
            var identity = context.User.GetFirebaseUid() ?? context.User.GetEmail();
            if (!string.IsNullOrWhiteSpace(identity))
            {
                return $"user:{identity.Trim().ToLowerInvariant()}";
            }
        }

        var remoteIp = context.Connection.RemoteIpAddress?.ToString();
        return !string.IsNullOrWhiteSpace(remoteIp)
            ? $"ip:{remoteIp}"
            : "ip:unknown";
    }

    private static int ResolvePositiveInt(IConfiguration configuration, string key, int fallback)
    {
        var raw = configuration[key];
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed > 0
            ? parsed
            : fallback;
    }
}
