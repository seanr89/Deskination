using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BookingApi.Data;
using BookingApi.Endpoints;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BookingApi.Tests;

public sealed class HttpPerformanceAndCachingTests(TestWebApplicationFactory factory)
    : IClassFixture<TestWebApplicationFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public async Task LocationsAndDesks_ServeGzipAndBrotliCompressedJsonWhenRequested()
    {
        await factory.EnsureSeededAsync();

        // Use a raw HttpClient without AutomaticDecompression so we can inspect Content-Encoding directly.
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee",
            uid: "sarah-comp");

        using (var gzipRequest = new HttpRequestMessage(HttpMethod.Get, "/api/locations"))
        {
            gzipRequest.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("gzip"));
            using var gzipResponse = await client.SendAsync(gzipRequest);

            Assert.Equal(HttpStatusCode.OK, gzipResponse.StatusCode);
            Assert.Contains("gzip", gzipResponse.Content.Headers.ContentEncoding, StringComparer.OrdinalIgnoreCase);

            await using var rawStream = await gzipResponse.Content.ReadAsStreamAsync();
            await using var decompressed = new GZipStream(rawStream, CompressionMode.Decompress);
            var locations = await JsonSerializer.DeserializeAsync<List<Location>>(decompressed, JsonOptions);
            Assert.NotNull(locations);
            Assert.NotEmpty(locations);
        }

        using (var brRequest = new HttpRequestMessage(HttpMethod.Get, "/api/desks"))
        {
            brRequest.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));
            using var brResponse = await client.SendAsync(brRequest);

            Assert.Equal(HttpStatusCode.OK, brResponse.StatusCode);
            Assert.Contains("br", brResponse.Content.Headers.ContentEncoding, StringComparer.OrdinalIgnoreCase);

            await using var rawStream = await brResponse.Content.ReadAsStreamAsync();
            await using var decompressed = new BrotliStream(rawStream, CompressionMode.Decompress);
            var desks = await JsonSerializer.DeserializeAsync<List<Desk>>(decompressed, JsonOptions);
            Assert.NotNull(desks);
            Assert.NotEmpty(desks);
        }
    }

    [Fact]
    public async Task GetLocations_SupportsETagCacheControlAndConditional304NotModified()
    {
        await factory.EnsureSeededAsync();

        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin",
            uid: "admin-etag-loc");

        // 1. Initial GET returns 200 OK with ETag, Cache-Control, and Vary
        using var initialResponse = await adminClient.GetAsync("/api/locations");
        Assert.Equal(HttpStatusCode.OK, initialResponse.StatusCode);
        Assert.NotNull(initialResponse.Headers.ETag);
        Assert.NotNull(initialResponse.Headers.CacheControl);
        Assert.True(initialResponse.Headers.CacheControl!.Private);
        Assert.True(initialResponse.Headers.CacheControl!.NoCache);
        Assert.Contains("Authorization", initialResponse.Headers.Vary, StringComparer.OrdinalIgnoreCase);

        var initialETag = initialResponse.Headers.ETag!;

        // 2. Conditional GET with matching ETag returns 304 Not Modified with empty body
        using (var conditionalRequest = new HttpRequestMessage(HttpMethod.Get, "/api/locations"))
        {
            conditionalRequest.Headers.IfNoneMatch.Add(initialETag);
            using var notModifiedResponse = await adminClient.SendAsync(conditionalRequest);

            Assert.Equal(HttpStatusCode.NotModified, notModifiedResponse.StatusCode);
            Assert.Equal(initialETag, notModifiedResponse.Headers.ETag);
            Assert.Empty(await notModifiedResponse.Content.ReadAsByteArrayAsync());
        }

        // 3. Conditional GET with weak ETag form also returns 304 Not Modified per RFC 9110
        using (var weakRequest = new HttpRequestMessage(HttpMethod.Get, "/api/locations"))
        {
            weakRequest.Headers.IfNoneMatch.Add(new EntityTagHeaderValue(initialETag.Tag, isWeak: true));
            using var weakResponse = await adminClient.SendAsync(weakRequest);
            Assert.Equal(HttpStatusCode.NotModified, weakResponse.StatusCode);
        }

        // 4. Mutate locations -> old ETag is invalidated and returns 200 OK with a new ETag
        var createdLocationId = $"loc-etag-test-{Guid.NewGuid():N}";
        using var createResponse = await adminClient.PostAsJsonAsync("/api/locations", new
        {
            id = createdLocationId,
            name = "ETag Verification Office",
            city = "Edinburgh",
            country = "United Kingdom",
            address = "1 Princes Street",
            timezone = "Europe/London"
        });
        Assert.Equal(HttpStatusCode.Created, createResponse.StatusCode);

        try
        {
            using var staleRequest = new HttpRequestMessage(HttpMethod.Get, "/api/locations");
            staleRequest.Headers.IfNoneMatch.Add(initialETag);
            using var refreshedResponse = await adminClient.SendAsync(staleRequest);

            Assert.Equal(HttpStatusCode.OK, refreshedResponse.StatusCode);
            Assert.NotNull(refreshedResponse.Headers.ETag);
            Assert.NotEqual(initialETag, refreshedResponse.Headers.ETag);
        }
        finally
        {
            await adminClient.DeleteAsync($"/api/locations/{createdLocationId}");
        }
    }

    [Fact]
    public async Task GetDesks_SupportsETagCacheControlAndConditional304NotModified()
    {
        await factory.EnsureSeededAsync();

        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee",
            uid: "sarah-etag-desks");

        using var firstResponse = await client.GetAsync("/api/desks?locationId=loc-london&limit=5&offset=0");
        Assert.Equal(HttpStatusCode.OK, firstResponse.StatusCode);
        Assert.NotNull(firstResponse.Headers.ETag);
        Assert.NotNull(firstResponse.Headers.CacheControl);
        Assert.True(firstResponse.Headers.CacheControl!.Private);
        Assert.True(firstResponse.Headers.CacheControl!.NoCache);

        var pageOneETag = firstResponse.Headers.ETag!;

        // Same query with matching ETag -> 304 Not Modified
        using (var conditionalRequest = new HttpRequestMessage(HttpMethod.Get, "/api/desks?locationId=loc-london&limit=5&offset=0"))
        {
            conditionalRequest.Headers.IfNoneMatch.Add(pageOneETag);
            using var notModified = await client.SendAsync(conditionalRequest);
            Assert.Equal(HttpStatusCode.NotModified, notModified.StatusCode);
            Assert.Equal(pageOneETag, notModified.Headers.ETag);
        }

        // Different pagination offset -> different ETag, returns 200 OK
        using (var pageTwoRequest = new HttpRequestMessage(HttpMethod.Get, "/api/desks?locationId=loc-london&limit=5&offset=5"))
        {
            pageTwoRequest.Headers.IfNoneMatch.Add(pageOneETag);
            using var pageTwoResponse = await client.SendAsync(pageTwoRequest);
            Assert.Equal(HttpStatusCode.OK, pageTwoResponse.StatusCode);
            Assert.NotNull(pageTwoResponse.Headers.ETag);
            Assert.NotEqual(pageOneETag, pageTwoResponse.Headers.ETag);
        }
    }

    [Fact]
    public void AddDeskinationDatabase_RegistersDbContextPoolWithConfiguredCommandTimeout()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Port=5432;Database=deskination_test;Username=deskination;Password=test",
                ["Database:CommandTimeoutSeconds"] = "20",
                ["Database:PoolSize"] = "64"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddDeskinationDatabase(config);

        // Verify DbContextPool registration is present
        Assert.Contains(services, d =>
            d.ServiceType.IsGenericType &&
            d.ServiceType.Name.Contains("IDbContextPool", StringComparison.Ordinal) &&
            d.ServiceType.GenericTypeArguments.Contains(typeof(DeskinationDbContext)));

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<DbContextOptions<DeskinationDbContext>>();
        var relationalExtension = RelationalOptionsExtension.Extract(options);

        Assert.NotNull(relationalExtension);
        Assert.Equal(20, relationalExtension.CommandTimeout);
    }

    [Fact]
    public void AddDeskinationDatabase_DefaultsCommandTimeoutTo30Seconds()
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "Host=localhost;Port=5432;Database=deskination_test;Username=deskination;Password=test"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddDeskinationDatabase(config);

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<DbContextOptions<DeskinationDbContext>>();
        var relationalExtension = RelationalOptionsExtension.Extract(options);

        Assert.NotNull(relationalExtension);
        Assert.Equal(DatabaseConfigurationExtensions.DefaultCommandTimeoutSeconds, relationalExtension.CommandTimeout);
    }
}
