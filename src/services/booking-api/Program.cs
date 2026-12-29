using System.IO.Compression;
using System.Net;
using System.Text.Json;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Endpoints;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    options.SerializerOptions.DictionaryKeyPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
    ConfigureForwardedHeaders(options, builder.Configuration, builder.Environment));

builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<BrotliCompressionProvider>();
    options.Providers.Add<GzipCompressionProvider>();
    options.MimeTypes = ResponseCompressionDefaults.MimeTypes.Concat([
        "application/json",
        "application/problem+json"
    ]);
});

builder.Services.Configure<BrotliCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.Configure<GzipCompressionProviderOptions>(options =>
{
    options.Level = CompressionLevel.Fastest;
});

builder.Services.AddOpenApi();

var allowedOrigins = ResolveCorsAllowedOrigins(builder.Configuration);

builder.Services.AddCors(options =>
{
    options.AddPolicy("DeskUiClient", policy =>
        policy.WithOrigins(allowedOrigins)
              .AllowAnyHeader()
              .AllowAnyMethod()
              .WithExposedHeaders(
                  PaginationHelper.TotalCountHeader,
                  PaginationHelper.HasMoreHeader,
                  PaginationHelper.NextCursorHeader,
                  HttpCachingHelper.ETagHeader));
});

builder.Services.AddDeskinationDatabase(builder.Configuration);
builder.Services.AddFirebaseAuthentication(builder.Configuration);
builder.Services.AddDeskinationRateLimiting(builder.Configuration);

var app = builder.Build();

app.UseForwardedHeaders();

await app.Services.ApplyDatabaseMigrationsAsync(app.Configuration, app.Logger);
await DeskinationSeeder.EnsureSeededAsync(app.Services);

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseCors("DeskUiClient");
app.UseResponseCompression();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

app.MapGet("/api/health", async (
    DeskinationDbContext db,
    CancellationToken cancellationToken) =>
{
    var canConnect = await db.Database.CanConnectAsync(cancellationToken);
    var payload = new
    {
        status = canConnect ? "healthy" : "unhealthy",
        service = "booking-api",
        databaseConnected = canConnect,
        timestampUtc = DateTimeOffset.UtcNow
    };

    return canConnect
        ? Results.Ok(payload)
        : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
})
.WithName("GetHealth")
.WithTags("Diagnostics");

app.MapGet("/api/diagnostics", async (
    IConfiguration configuration,
    FirebaseAuthOptions firebaseOptions,
    DeskinationDbContext db,
    CancellationToken cancellationToken) =>
{
    var connectionString = configuration.GetConnectionString("DefaultConnection");
    var canConnect = await db.Database.CanConnectAsync(cancellationToken);
    var provider = db.Database.ProviderName ?? "Unknown";
    return Results.Ok(new
    {
        status = canConnect ? "healthy" : "unhealthy",
        service = "booking-api",
        environment = app.Environment.EnvironmentName,
        firebaseProjectId = firebaseOptions.ProjectId,
        databaseConfigured = !string.IsNullOrWhiteSpace(connectionString),
        databaseConnected = canConnect,
        databaseProvider = provider,
        counts = new
        {
            users = await db.Users.CountAsync(cancellationToken),
            locations = await db.Locations.CountAsync(cancellationToken),
            desks = await db.Desks.CountAsync(cancellationToken),
            bookings = await db.Bookings.CountAsync(cancellationToken)
        },
        timestampUtc = DateTimeOffset.UtcNow
    });
})
.RequireAuthorization(AuthPolicies.AdminOnly)
.WithName("GetDiagnostics")
.WithTags("Diagnostics");

app.MapAuthEndpoints();
app.MapUsersEndpoints();
app.MapManagerEndpoints();
app.MapLocationsEndpoints();
app.MapDesksEndpoints();
app.MapBookingsEndpoints();
app.MapWorkspaceEndpoints();

app.Run();

public partial class Program
{
    private static readonly string[] DefaultCorsOrigins =
    [
        "http://localhost:3000",
        "http://localhost:5173"
    ];

    /// <summary>
    /// Resolves allowed CORS origins from scalar or array configuration under <c>Cors:AllowedOrigins</c>.
    /// </summary>
    public static string[] ResolveCorsAllowedOrigins(IConfiguration configuration)
    {
        var section = configuration.GetSection("Cors:AllowedOrigins");
        IEnumerable<string?> rawValues = !string.IsNullOrWhiteSpace(section.Value)
            ? [section.Value]
            : section.GetChildren().Select(c => c.Value);

        var origins = rawValues
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .SelectMany(v => v!.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(origin => origin.TrimEnd('/'))
            .Where(origin => !string.IsNullOrWhiteSpace(origin))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return origins.Length > 0 ? origins : DefaultCorsOrigins;
    }

    /// <summary>
    /// Configures reverse-proxy <see cref="ForwardedHeadersOptions"/> trust boundaries.
    /// Non-Development environments strictly trust loopback plus explicitly configured
    /// <c>ForwardedHeaders:KnownProxies</c> and <c>ForwardedHeaders:KnownIPNetworks</c>
    /// (or <c>ForwardedHeaders:KnownNetworks</c>).
    /// </summary>
    public static void ConfigureForwardedHeaders(
        ForwardedHeadersOptions options,
        IConfiguration configuration,
        IHostEnvironment environment)
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;

        var forwardLimit = configuration.GetValue<int?>("ForwardedHeaders:ForwardLimit");
        options.ForwardLimit = forwardLimit is > 0 ? forwardLimit.Value : 1;

        var configuredProxies = ResolveMultiValueSetting(configuration, "ForwardedHeaders:KnownProxies")
            .Select(raw => IPAddress.TryParse(raw, out var ip) ? ip : null)
            .Where(ip => ip is not null)
            .Select(ip => ip!)
            .Distinct()
            .ToArray();

        var configuredNetworks = ResolveMultiValueSetting(configuration, "ForwardedHeaders:KnownIPNetworks")
            .Concat(ResolveMultiValueSetting(configuration, "ForwardedHeaders:KnownNetworks"))
            .Select(raw => System.Net.IPNetwork.TryParse(raw, out var network) ? (System.Net.IPNetwork?)network : null)
            .Where(network => network.HasValue)
            .Select(network => network!.Value)
            .Distinct()
            .ToArray();

        if (environment.IsDevelopment() && configuredProxies.Length == 0 && configuredNetworks.Length == 0)
        {
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
            return;
        }

        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();

        options.KnownProxies.Add(IPAddress.Loopback);
        options.KnownProxies.Add(IPAddress.IPv6Loopback);

        foreach (var proxy in configuredProxies)
        {
            if (!options.KnownProxies.Contains(proxy))
            {
                options.KnownProxies.Add(proxy);
            }
        }

        foreach (var network in configuredNetworks)
        {
            if (!options.KnownIPNetworks.Contains(network))
            {
                options.KnownIPNetworks.Add(network);
            }
        }
    }

    private static IEnumerable<string> ResolveMultiValueSetting(IConfiguration configuration, string key)
    {
        var section = configuration.GetSection(key);
        IEnumerable<string?> rawValues = !string.IsNullOrWhiteSpace(section.Value)
            ? [section.Value]
            : section.GetChildren().Select(c => c.Value);

        return rawValues
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .SelectMany(v => v!.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(v => !string.IsNullOrWhiteSpace(v));
    }
}


