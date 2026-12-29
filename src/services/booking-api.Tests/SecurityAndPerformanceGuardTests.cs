using System.Text.RegularExpressions;
using BookingApi.Auth;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BookingApi.Tests;

/// <summary>
/// Automated architectural guards preventing regressions in endpoint authorization,
/// full-table in-memory loading, and N+1 database queries inside loops.
/// </summary>
public sealed class SecurityAndPerformanceGuardTests(TestWebApplicationFactory factory)
    : IClassFixture<TestWebApplicationFactory>
{
    private static readonly Regex UnfilteredFullTableToListRegex = new(
        @"db\.(Users|Desks|Bookings)\s*(?:\.\s*AsNoTracking\s*\(\s*\))?\s*\.\s*ToListAsync\s*\(",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex AsyncDbQueryCallRegex = new(
        @"\.(FindAsync|FirstOrDefaultAsync|SingleOrDefaultAsync|AnyAsync|ToListAsync|CountAsync|ExecuteUpdateAsync|ExecuteDeleteAsync|ExecuteSqlRawAsync|ExecuteSqlInterpolatedAsync)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex LoopKeywordRegex = new(
        @"\b(foreach|for)\s*\(",
        RegexOptions.Compiled);

    private static readonly Regex UnindexedUserKeyToLowerEqualityRegex = new(
        @"\.\s*(Id|Email)\s*\.\s*ToLower(?:Invariant)?\s*\(\s*\)\s*==",
        RegexOptions.Compiled);

    private static readonly HashSet<string> MutationMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Post,
        HttpMethods.Put,
        HttpMethods.Patch,
        HttpMethods.Delete
    };

    [Fact]
    public void AllEndpoints_EnforceExpectedAuthorizationPolicies()
    {
        var endpointDataSource = factory.Services.GetRequiredService<EndpointDataSource>();
        var routeEndpoints = endpointDataSource.Endpoints.OfType<RouteEndpoint>().ToList();

        Assert.NotEmpty(routeEndpoints);

        var violations = new List<string>();

        foreach (var endpoint in routeEndpoints)
        {
            var rawPattern = endpoint.RoutePattern.RawText ?? string.Empty;
            var pattern = rawPattern.StartsWith('/') ? rawPattern : $"/{rawPattern}";
            var methods = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [];
            var authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();

            var isAllowAnonymous =
                string.Equals(pattern, "/api/health", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(pattern, "/api/auth/status", StringComparison.OrdinalIgnoreCase) ||
                pattern.StartsWith("/openapi", StringComparison.OrdinalIgnoreCase);

            if (isAllowAnonymous)
            {
                continue;
            }

            var methodSummary = methods.Count > 0 ? string.Join(",", methods) : "*";

            if (authorizeData.Count == 0)
            {
                violations.Add($"Route '{methodSummary} {pattern}' is missing authorization metadata.");
                continue;
            }

            var requiresOwner =
                string.Equals(pattern, "/api/auth/owner-check", StringComparison.OrdinalIgnoreCase);

            if (requiresOwner &&
                !authorizeData.Any(a => string.Equals(a.Policy, AuthPolicies.OwnerOnly, StringComparison.Ordinal)))
            {
                violations.Add($"Route '{methodSummary} {pattern}' must require policy '{AuthPolicies.OwnerOnly}'.");
            }

            var requiresAdmin =
                RequiresAdminPolicy(pattern, methods);

            if (requiresAdmin &&
                !authorizeData.Any(a => string.Equals(a.Policy, AuthPolicies.AdminOnly, StringComparison.Ordinal)))
            {
                violations.Add($"Route '{methodSummary} {pattern}' must require policy '{AuthPolicies.AdminOnly}'.");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void EndpointsAndAuth_DoNotLoadUnfilteredFullTablesIntoMemory()
    {
        var violations = new List<string>();

        foreach (var filePath in GetBackendAuthAndEndpointFiles())
        {
            var content = File.ReadAllText(filePath);
            var matches = UnfilteredFullTableToListRegex.Matches(content);
            foreach (Match match in matches)
            {
                violations.Add($"{Path.GetFileName(filePath)}: unfiltered full-table query '{match.Value.Trim()}'.");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void EndpointsAndAuth_DoNotExecuteDbQueriesInsideLoops()
    {
        var violations = new List<string>();

        foreach (var filePath in GetBackendAuthAndEndpointFiles())
        {
            var lines = File.ReadAllLines(filePath);
            var braceDepth = 0;
            var pendingLoopHeader = false;
            var headerParenDepth = 0;
            var awaitingLoopBodyBrace = false;
            var loopBraceDepths = new Stack<int>();

            for (var i = 0; i < lines.Length; i++)
            {
                var line = StripLineComment(lines[i]);

                if (!pendingLoopHeader && !awaitingLoopBodyBrace && LoopKeywordRegex.IsMatch(line))
                {
                    pendingLoopHeader = true;
                    headerParenDepth = 0;
                }

                if (loopBraceDepths.Count > 0)
                {
                    var match = AsyncDbQueryCallRegex.Match(line);
                    if (match.Success)
                    {
                        violations.Add(
                            $"{Path.GetFileName(filePath)}:{i + 1}: potential N+1 DB call '{match.Value.Trim()}' inside loop.");
                    }
                }

                foreach (var ch in line)
                {
                    if (pendingLoopHeader)
                    {
                        if (ch == '(')
                        {
                            headerParenDepth++;
                        }
                        else if (ch == ')')
                        {
                            headerParenDepth--;
                            if (headerParenDepth <= 0)
                            {
                                pendingLoopHeader = false;
                                awaitingLoopBodyBrace = true;
                            }
                        }

                        continue;
                    }

                    if (ch == '{')
                    {
                        braceDepth++;
                        if (awaitingLoopBodyBrace)
                        {
                            loopBraceDepths.Push(braceDepth);
                            awaitingLoopBodyBrace = false;
                        }
                    }
                    else if (ch == '}')
                    {
                        if (loopBraceDepths.Count > 0 && loopBraceDepths.Peek() == braceDepth)
                        {
                            loopBraceDepths.Pop();
                        }

                        braceDepth = Math.Max(0, braceDepth - 1);
                    }
                    else if (ch == ';' && awaitingLoopBodyBrace)
                    {
                        awaitingLoopBodyBrace = false;
                    }
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("await db.Bookings.Where(b => b.Id == id).ExecuteUpdateAsync(s => s, ct);")]
    [InlineData("await db.Bookings.Where(b => b.Id == id).ExecuteDeleteAsync(ct);")]
    [InlineData("await db.Database.ExecuteSqlRawAsync(sql, args, ct);")]
    [InlineData("await db.Database.ExecuteSqlInterpolatedAsync($\"DELETE FROM x\", ct);")]
    [InlineData("await db.Users.AnyAsync(u => u.Id == id, ct);")]
    [InlineData("await db.Users.SingleOrDefaultAsync(u => u.Id == id, ct);")]
    public void LoopDbQueryRegex_FlagsBulkAndExistenceOperations(string snippet)
    {
        Assert.Matches(AsyncDbQueryCallRegex, snippet);
    }

    [Fact]
    public void EndpointsAndAuth_DoNotWrapUserIdOrEmailInToLowerEquality()
    {
        var violations = new List<string>();

        foreach (var filePath in GetBackendAuthAndEndpointFiles())
        {
            var content = File.ReadAllText(filePath);
            var matches = UnindexedUserKeyToLowerEqualityRegex.Matches(content);
            foreach (Match match in matches)
            {
                violations.Add($"{Path.GetFileName(filePath)}: unindexed column wrapper '{match.Value.Trim()}'.");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void CollectionListEndpoints_AlwaysBoundQueriesWithTake()
    {
        var apiRoot = LocateBookingApiDirectory();
        var filesToCheck = new[]
        {
            Path.Combine(apiRoot, "Endpoints", "BookingsEndpoints.cs"),
            Path.Combine(apiRoot, "Endpoints", "UsersEndpoints.cs"),
            Path.Combine(apiRoot, "Endpoints", "DesksEndpoints.cs")
        };

        var violations = new List<string>();
        foreach (var filePath in filesToCheck)
        {
            var content = File.ReadAllText(filePath);
            var mapGetIndex = content.IndexOf("group.MapGet(\"/\"", StringComparison.Ordinal);
            if (mapGetIndex < 0)
            {
                violations.Add($"{Path.GetFileName(filePath)}: missing collection MapGet(\"/\") handler.");
                continue;
            }

            var nextMapIndex = content.IndexOf("group.Map", mapGetIndex + 10, StringComparison.Ordinal);
            var handlerBody = nextMapIndex > mapGetIndex
                ? content[mapGetIndex..nextMapIndex]
                : content[mapGetIndex..];

            if (!handlerBody.Contains(".Take(", StringComparison.Ordinal))
            {
                violations.Add($"{Path.GetFileName(filePath)}: collection MapGet(\"/\") handler must bound results with .Take(...).");
            }

            if (!handlerBody.Contains("ApplyPaginationHeaders(", StringComparison.Ordinal))
            {
                violations.Add($"{Path.GetFileName(filePath)}: collection MapGet(\"/\") handler must emit pagination metadata headers.");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void DesksListEndpoint_PushesSearchToSqlAndDoesNotScanInMemory()
    {
        var apiRoot = LocateBookingApiDirectory();
        var desksFile = Path.Combine(apiRoot, "Endpoints", "DesksEndpoints.cs");
        var paginationFile = Path.Combine(apiRoot, "Endpoints", "PaginationHelper.cs");

        var desksContent = File.ReadAllText(desksFile);
        var paginationContent = File.ReadAllText(paginationFile);

        Assert.DoesNotContain("MaxDeskSearchScanLimit", desksContent, StringComparison.Ordinal);
        Assert.DoesNotContain("MaxDeskSearchScanLimit", paginationContent, StringComparison.Ordinal);

        var mapGetIndex = desksContent.IndexOf("group.MapGet(\"/\"", StringComparison.Ordinal);
        Assert.True(mapGetIndex >= 0, "DesksEndpoints.cs: missing collection MapGet(\"/\") handler.");

        var nextMapIndex = desksContent.IndexOf("group.Map", mapGetIndex + 10, StringComparison.Ordinal);
        var handlerBody = nextMapIndex > mapGetIndex
            ? desksContent[mapGetIndex..nextMapIndex]
            : desksContent[mapGetIndex..];

        var takeIndex = handlerBody.IndexOf(".Take(", StringComparison.Ordinal);
        var toListIndex = handlerBody.IndexOf(".ToListAsync(", StringComparison.Ordinal);

        Assert.True(takeIndex >= 0, "DesksEndpoints.cs MapGet(\"/\") must bound results with .Take(...).");
        Assert.True(toListIndex > takeIndex, "DesksEndpoints.cs MapGet(\"/\") must only call .ToListAsync() after .Take(...).");
        Assert.DoesNotContain("StringComparison.OrdinalIgnoreCase", handlerBody, StringComparison.Ordinal);
    }

    [Fact]
    public void DeleteAndResetFlows_UseTransactionalExecuteDeleteWithoutRemoveRange()
    {
        var apiRoot = LocateBookingApiDirectory();
        var endpointFiles = Directory.GetFiles(Path.Combine(apiRoot, "Endpoints"), "*.cs");
        var seederFile = Path.Combine(apiRoot, "Data", "DeskinationSeeder.cs");

        var violations = new List<string>();
        foreach (var filePath in endpointFiles.Append(seederFile))
        {
            var content = File.ReadAllText(filePath);
            if (content.Contains("RemoveRange(", StringComparison.Ordinal))
            {
                violations.Add($"{Path.GetFileName(filePath)}: must not use RemoveRange(...); use ExecuteDeleteAsync().");
            }
        }

        var locationsBody = ExtractMapHandlerBody(
            File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "LocationsEndpoints.cs")),
            "group.MapDelete(\"/{id}\"");
        if (!locationsBody.Contains("BeginTransactionAsync(", StringComparison.Ordinal) ||
            !locationsBody.Contains("ExecuteDeleteAsync(", StringComparison.Ordinal) ||
            locationsBody.Contains("ToListAsync(", StringComparison.Ordinal))
        {
            violations.Add("LocationsEndpoints.cs DELETE /{id} must use BeginTransactionAsync() + ExecuteDeleteAsync() with no ToListAsync().");
        }

        var desksBody = ExtractMapHandlerBody(
            File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "DesksEndpoints.cs")),
            "group.MapDelete(\"/{id}\"");
        if (!desksBody.Contains("BeginTransactionAsync(", StringComparison.Ordinal) ||
            !desksBody.Contains("ExecuteDeleteAsync(", StringComparison.Ordinal) ||
            desksBody.Contains("ToListAsync(", StringComparison.Ordinal))
        {
            violations.Add("DesksEndpoints.cs DELETE /{id} must use BeginTransactionAsync() + ExecuteDeleteAsync() with no ToListAsync().");
        }

        var seederContent = File.ReadAllText(seederFile);
        var resetStart = seederContent.IndexOf("ResetToDefaultsAsync(", StringComparison.Ordinal);
        Assert.True(resetStart >= 0, "DeskinationSeeder.cs: missing ResetToDefaultsAsync.");
        var resetBody = seederContent[resetStart..];

        var firstExecuteDelete = resetBody.IndexOf("ExecuteDeleteAsync(", StringComparison.Ordinal);
        var firstToList = resetBody.IndexOf("ToListAsync(", StringComparison.Ordinal);
        if (!resetBody.Contains("BeginTransactionAsync(", StringComparison.Ordinal) ||
            firstExecuteDelete < 0 ||
            (firstToList >= 0 && firstToList < firstExecuteDelete))
        {
            violations.Add("DeskinationSeeder.cs ResetToDefaultsAsync must use BeginTransactionAsync() and ExecuteDeleteAsync() without ToListAsync() prior to deletion.");
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void DbContextValueComparers_DoNotUseJsonSerializer()
    {
        var apiRoot = LocateBookingApiDirectory();
        var dbContextContent = File.ReadAllText(Path.Combine(apiRoot, "Data", "DeskinationDbContext.cs"));

        var matches = Regex.Matches(dbContextContent, @"new\s+ValueComparer<[\s\S]*?\);\s*", RegexOptions.Multiline);
        Assert.NotEmpty(matches);

        foreach (Match match in matches)
        {
            Assert.DoesNotContain("JsonSerializer.", match.Value, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Endpoints_ForwardCancellationTokenToAsyncEfCoreCalls()
    {
        var apiRoot = LocateBookingApiDirectory();
        var endpointFiles = Directory.GetFiles(Path.Combine(apiRoot, "Endpoints"), "*Endpoints.cs")
            .OrderBy(p => p, StringComparer.Ordinal)
            .ToList();

        Assert.NotEmpty(endpointFiles);

        var unforwardedCallRegex = new Regex(
            @"\.(ToListAsync|SaveChangesAsync|ExecuteDeleteAsync|BeginTransactionAsync|CommitAsync|RollbackAsync)\s*\(\s*\)",
            RegexOptions.Compiled);

        var violations = new List<string>();
        foreach (var filePath in endpointFiles)
        {
            var lines = File.ReadAllLines(filePath);
            for (var i = 0; i < lines.Length; i++)
            {
                var line = StripLineComment(lines[i]);
                var match = unforwardedCallRegex.Match(line);
                if (match.Success)
                {
                    violations.Add($"{Path.GetFileName(filePath)}:{i + 1}: EF Core call '{match.Value}' must forward CancellationToken.");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void AnalyticsAndStatsEndpoints_PushAggregationsToSqlInsteadOfMaterializingBookings()
    {
        var apiRoot = LocateBookingApiDirectory();

        var usersStatsBody = ExtractMapHandlerBody(
            File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "UsersEndpoints.cs")),
            "group.MapGet(\"/{id}/stats\"");
        Assert.Contains("BookingAnalyticsQueries.ComputeUserStatsAsync(", usersStatsBody, StringComparison.Ordinal);
        Assert.DoesNotContain("ToListAsync(", usersStatsBody, StringComparison.Ordinal);

        var occupancyRangeBody = ExtractMapHandlerBody(
            File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "LocationsEndpoints.cs")),
            "group.MapGet(\"/{id}/occupancy/range\"");
        Assert.Contains("BookingAnalyticsQueries.GetBookedDeskCountsByDateAsync(", occupancyRangeBody, StringComparison.Ordinal);
        Assert.DoesNotContain("ToListAsync(", occupancyRangeBody, StringComparison.Ordinal);

        var workspaceAnalyticsBody = ExtractMapHandlerBody(
            File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "WorkspaceEndpoints.cs")),
            "group.MapGet(\"/analytics\"");
        Assert.Contains("BookingAnalyticsQueries.GetBookedDeskCountsByDateAsync(", workspaceAnalyticsBody, StringComparison.Ordinal);
        Assert.Contains("BookingAnalyticsQueries.ComputeUserStatsAsync(", workspaceAnalyticsBody, StringComparison.Ordinal);
        Assert.DoesNotContain("ComputeUserStats(", workspaceAnalyticsBody, StringComparison.Ordinal);
    }

    [Fact]
    public void ColleaguesAndFloorElementEndpoints_UseSlimProjectionsAndTargetedUpdates()
    {
        var apiRoot = LocateBookingApiDirectory();
        var locationsSource = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "LocationsEndpoints.cs"));

        var colleaguesBody = ExtractMapHandlerBody(locationsSource, "group.MapGet(\"/{id}/colleagues\"");
        Assert.Contains("new ColleaguePresenceDto(", colleaguesBody, StringComparison.Ordinal);

        var updateElementsBody = ExtractMapHandlerBody(locationsSource, "group.MapPut(\"/{locationId}/floors/{floorId}/elements\"");
        Assert.DoesNotContain("db.Locations.Update(", updateElementsBody, StringComparison.Ordinal);
        Assert.Contains("PostgresUpdateFloorElementsSql", updateElementsBody, StringComparison.Ordinal);
    }

    [Fact]
    public void ConflictAndAvailabilityEndpoints_FilterInactiveBookingsInSql()
    {
        var apiRoot = LocateBookingApiDirectory();

        var bookingsSource = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "BookingsEndpoints.cs"));
        var createBookingBody = ExtractMapHandlerBody(bookingsSource, "group.MapPost(\"/\"");
        var updateBookingBody = ExtractMapHandlerBody(bookingsSource, "group.MapPut(\"/{id}\"");
        var approveBookingBody = ExtractMapHandlerBody(bookingsSource, "group.MapPost(\"/{id}/approve\"");

        foreach (var (name, body) in new[]
                 {
                     ("Bookings POST /", createBookingBody),
                     ("Bookings PUT /{id}", updateBookingBody),
                     ("Bookings POST /{id}/approve", approveBookingBody)
                 })
        {
            Assert.True(
                body.Contains("b.Status != BookingStatus.Cancelled", StringComparison.Ordinal) &&
                body.Contains("b.Status != BookingStatus.Rejected", StringComparison.Ordinal),
                $"{name} must exclude Cancelled and Rejected bookings in SQL.");
        }

        var desksSource = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "DesksEndpoints.cs"));
        var desksAvailabilityBody = ExtractMapHandlerBody(desksSource, "group.MapGet(\"/availability\"");
        var deskAvailabilityBody = ExtractMapHandlerBody(desksSource, "group.MapGet(\"/{id}/availability\"");

        foreach (var (name, body) in new[]
                 {
                     ("Desks GET /availability", desksAvailabilityBody),
                     ("Desks GET /{id}/availability", deskAvailabilityBody)
                 })
        {
            Assert.True(
                body.Contains("b.Status != BookingStatus.Cancelled", StringComparison.Ordinal) &&
                body.Contains("b.Status != BookingStatus.Rejected", StringComparison.Ordinal),
                $"{name} must exclude Cancelled and Rejected bookings in SQL.");
        }

        var workspaceSource = File.ReadAllText(Path.Combine(apiRoot, "Endpoints", "WorkspaceEndpoints.cs"));
        var analyticsBody = ExtractMapHandlerBody(workspaceSource, "group.MapGet(\"/analytics\"");
        Assert.True(
            analyticsBody.Contains("b.Status != BookingStatus.Cancelled", StringComparison.Ordinal) &&
            analyticsBody.Contains("b.Status != BookingStatus.Rejected", StringComparison.Ordinal),
            "Workspace GET /analytics must exclude Cancelled and Rejected bookings in SQL.");
    }

    private static string ExtractMapHandlerBody(string fileContent, string mapSignature)
    {
        var start = fileContent.IndexOf(mapSignature, StringComparison.Ordinal);
        Assert.True(start >= 0, $"Missing handler '{mapSignature}'.");

        var nextMap = fileContent.IndexOf("group.Map", start + mapSignature.Length, StringComparison.Ordinal);
        return nextMap > start ? fileContent[start..nextMap] : fileContent[start..];
    }

    private static bool RequiresAdminPolicy(string pattern, IReadOnlyList<string> methods)
    {
        if (string.Equals(pattern, "/api/auth/admin-check", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(pattern, "/api/diagnostics", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (pattern.EndsWith("/approve", StringComparison.OrdinalIgnoreCase) ||
            pattern.EndsWith("/reject", StringComparison.OrdinalIgnoreCase))
        {
            return methods.Any(m => string.Equals(m, HttpMethods.Post, StringComparison.OrdinalIgnoreCase));
        }

        var hasMutationMethod = methods.Any(m => MutationMethods.Contains(m));
        if (!hasMutationMethod)
        {
            return false;
        }

        if (pattern.StartsWith("/api/users", StringComparison.OrdinalIgnoreCase))
        {
            var isSelfProfileUpdate =
                string.Equals(pattern, "/api/users/me", StringComparison.OrdinalIgnoreCase) &&
                methods.All(m => string.Equals(m, HttpMethods.Put, StringComparison.OrdinalIgnoreCase));
            return !isSelfProfileUpdate;
        }

        return pattern.StartsWith("/api/locations", StringComparison.OrdinalIgnoreCase) ||
               pattern.StartsWith("/api/desks", StringComparison.OrdinalIgnoreCase) ||
               pattern.StartsWith("/api/workspace", StringComparison.OrdinalIgnoreCase);
    }

    private static IReadOnlyList<string> GetBackendAuthAndEndpointFiles()
    {
        var apiRoot = LocateBookingApiDirectory();
        var authFiles = Directory.GetFiles(Path.Combine(apiRoot, "Auth"), "*.cs");
        var endpointFiles = Directory.GetFiles(Path.Combine(apiRoot, "Endpoints"), "*.cs");
        return authFiles.Concat(endpointFiles).OrderBy(p => p, StringComparer.Ordinal).ToList();
    }

    private static string LocateBookingApiDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);
        while (current is not null)
        {
            var candidate = Path.Combine(current.FullName, "src", "services", "booking-api");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate 'src/services/booking-api' from test base directory.");
    }

    private static string StripLineComment(string line)
    {
        var commentIndex = line.IndexOf("//", StringComparison.Ordinal);
        return commentIndex >= 0 ? line[..commentIndex] : line;
    }
}
