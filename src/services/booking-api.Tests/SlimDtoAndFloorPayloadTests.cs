using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using BookingApi.Data;
using BookingApi.Endpoints;
using BookingApi.Models;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BookingApi.Tests;

public sealed class SlimDtoAndFloorPayloadTests(SqlCaptureWebApplicationFactory factory)
    : IClassFixture<SqlCaptureWebApplicationFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private static readonly string[] ExpectedColleagueKeys =
    [
        "id",
        "userId",
        "userName",
        "userDepartment",
        "deskId",
        "deskCode",
        "floorId",
        "slot",
        "status"
    ];

    private static readonly string[] ForbiddenColleagueKeys =
    [
        "userEmail",
        "notes",
        "approvalReason",
        "reviewedBy",
        "reviewedAt",
        "reviewNotes",
        "createdAt",
        "cancelledAt",
        "checkInAt"
    ];

    private static readonly string[] ExpectedBookingListKeys =
    [
        "id",
        "deskId",
        "deskCode",
        "deskName",
        "locationId",
        "locationName",
        "floorId",
        "floorName",
        "userId",
        "userName",
        "userDepartment",
        "date",
        "slot",
        "status",
        "createdAt"
    ];

    private static readonly string[] ForbiddenBookingListKeys =
    [
        "userEmail",
        "notes",
        "approvalReason",
        "reviewedBy",
        "reviewedAt",
        "reviewNotes",
        "cancelledAt",
        "checkInAt"
    ];

    private static bool IsSelectFromTable(string sql, string tableName) =>
        Regex.IsMatch(sql, $@"\bFROM\s+""{Regex.Escape(tableName)}""", RegexOptions.IgnoreCase);

    private static string FutureWeekday(int minDaysAhead)
    {
        var date = BookingDomainRules.GetTodayUtcDate().AddDays(minDaysAhead);
        while (date.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            date = date.AddDays(1);
        }

        return date.ToString("yyyy-MM-dd");
    }

    [Fact]
    public async Task ColleaguesEndpoint_ProjectsExactSlimDtoAndOmitsSensitiveFieldsFromSqlAndJson()
    {
        await factory.EnsureSeededAsync();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var testDate = FutureWeekday(40);
        var bookingId = $"bkg-col-{suffix}";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Bookings.Add(new Booking(
                Id: bookingId,
                DeskId: "desk-ldn-401",
                DeskCode: "LDN-401",
                DeskName: "Desk 401",
                LocationId: "loc-london",
                LocationName: "London HQ",
                FloorId: "flr-ldn-4",
                FloorName: "Level 4",
                UserId: "usr-sarah",
                UserName: "Sarah Chen",
                UserEmail: "sarah.chen@acme-corp.internal",
                UserDepartment: "Frontend Engineering",
                Date: testDate,
                Slot: SlotType.Morning,
                Status: BookingStatus.Confirmed,
                CreatedAt: DateTimeOffset.UtcNow.ToString("O"),
                Notes: "Private medical appointment note",
                ApprovalReason: "Confidential justification",
                ReviewedBy: "Elena Rostova",
                ReviewedAt: DateTimeOffset.UtcNow.ToString("O"),
                ReviewNotes: "Private manager note"));
            await db.SaveChangesAsync();
        }

        var client = factory.CreateAuthenticatedClient("marcus.vance@acme-corp.internal", role: "employee");

        factory.SqlCapture.Clear();
        var json = await client.GetStringAsync($"/api/locations/loc-london/colleagues?date={testDate}");
        var sqls = factory.SqlCapture.Snapshot();

        var bookingSelects = sqls.Where(s => IsSelectFromTable(s, "Bookings")).ToList();
        Assert.NotEmpty(bookingSelects);
        foreach (var sql in bookingSelects)
        {
            Assert.DoesNotContain("\"UserEmail\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"Notes\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ApprovalReason\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ReviewNotes\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ReviewedBy\"", sql, StringComparison.Ordinal);
        }

        using var doc = JsonDocument.Parse(json);
        var match = doc.RootElement.EnumerateArray()
            .Single(e => e.GetProperty("id").GetString() == bookingId);

        var actualKeys = match.EnumerateObject().Select(p => p.Name).OrderBy(k => k).ToArray();
        Assert.Equal(ExpectedColleagueKeys.OrderBy(k => k).ToArray(), actualKeys);

        foreach (var forbidden in ForbiddenColleagueKeys)
        {
            Assert.False(match.TryGetProperty(forbidden, out _), $"Forbidden property '{forbidden}' leaked.");
        }
    }

    [Fact]
    public async Task WorkspaceAnalytics_ProjectsSlimColleaguesAndHonorsOptInIncludeFlags()
    {
        await factory.EnsureSeededAsync();
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var today = FutureWeekday(50);
        var selected = FutureWeekday(52);
        var bookingId = $"bkg-ws-slim-{suffix}";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Bookings.Add(new Booking(
                Id: bookingId,
                DeskId: "desk-ldn-402",
                DeskCode: "LDN-402",
                DeskName: "Desk 402",
                LocationId: "loc-london",
                LocationName: "London HQ",
                FloorId: "flr-ldn-4",
                FloorName: "Level 4",
                UserId: "usr-sarah",
                UserName: "Sarah Chen",
                UserEmail: "sarah.chen@acme-corp.internal",
                UserDepartment: "Frontend Engineering",
                Date: selected,
                Slot: SlotType.Afternoon,
                Status: BookingStatus.Confirmed,
                CreatedAt: DateTimeOffset.UtcNow.ToString("O"),
                Notes: "Secret note",
                ApprovalReason: "Secret reason",
                ReviewNotes: "Secret review"));
            await db.SaveChangesAsync();
        }

        var client = factory.CreateAuthenticatedClient("marcus.vance@acme-corp.internal", role: "employee");

        // 1. Default analytics includes slim colleaguesByDate with exact 9 keys and no sensitive SQL columns
        factory.SqlCapture.Clear();
        var fullJson = await client.GetStringAsync(
            $"/api/workspace/analytics?locationId=loc-london&todayDate={today}&selectedDate={selected}&advanceDays=7&userId=usr-sarah");
        var fullSqls = factory.SqlCapture.Snapshot();

        Assert.DoesNotContain(fullSqls.Where(s => IsSelectFromTable(s, "Bookings")), s =>
            s.Contains("\"UserEmail\"", StringComparison.Ordinal) ||
            s.Contains("\"Notes\"", StringComparison.Ordinal) ||
            s.Contains("\"ApprovalReason\"", StringComparison.Ordinal) ||
            s.Contains("\"ReviewNotes\"", StringComparison.Ordinal));

        using (var doc = JsonDocument.Parse(fullJson))
        {
            var colEntry = doc.RootElement
                .GetProperty("colleaguesByDate")
                .GetProperty(selected)
                .EnumerateArray()
                .Single(e => e.GetProperty("id").GetString() == bookingId);

            var actualKeys = colEntry.EnumerateObject().Select(p => p.Name).OrderBy(k => k).ToArray();
            Assert.Equal(ExpectedColleagueKeys.OrderBy(k => k).ToArray(), actualKeys);
            Assert.NotEqual(JsonValueKind.Null, doc.RootElement.GetProperty("userStats").ValueKind);
        }

        // 2. includeColleagues=false -> colleaguesByDate empty, availability still accurate
        var noColleagues = await client.GetFromJsonAsync<WorkspaceAnalyticsResponse>(
            $"/api/workspace/analytics?locationId=loc-london&todayDate={today}&selectedDate={selected}&advanceDays=7&userId=usr-sarah&includeColleagues=false",
            JsonOptions);
        Assert.NotNull(noColleagues);
        Assert.Empty(noColleagues.ColleaguesByDate);
        Assert.False(noColleagues.AvailabilityByDate[selected]["desk-ldn-402"].Afternoon);
        Assert.True(noColleagues.AvailabilityByDate[selected]["desk-ldn-402"].Morning);

        // 3. includeOccupancy=false -> occupancyByDate empty, no GROUP BY query on Bookings
        factory.SqlCapture.Clear();
        var noOccupancy = await client.GetFromJsonAsync<WorkspaceAnalyticsResponse>(
            $"/api/workspace/analytics?locationId=loc-london&todayDate={today}&selectedDate={selected}&advanceDays=7&includeOccupancy=false&includeUserStats=false",
            JsonOptions);
        var noOccSqls = factory.SqlCapture.Snapshot();
        Assert.NotNull(noOccupancy);
        Assert.Empty(noOccupancy.OccupancyByDate);
        Assert.DoesNotContain(noOccSqls, s =>
            IsSelectFromTable(s, "Bookings") && s.Contains("GROUP BY", StringComparison.OrdinalIgnoreCase));

        // 4. Occupancy only -> zero Users queries, Desks uses COUNT(*)
        factory.SqlCapture.Clear();
        var occOnly = await client.GetFromJsonAsync<WorkspaceAnalyticsResponse>(
            $"/api/workspace/analytics?locationId=loc-london&todayDate={today}&selectedDate={selected}&advanceDays=7&userId=usr-sarah&includeAvailability=false&includeOccupancy=true&includeColleagues=false&includeUserStats=false",
            JsonOptions);
        var occOnlySqls = factory.SqlCapture.Snapshot();
        Assert.NotNull(occOnly);
        Assert.Empty(occOnly.AvailabilityByDate);
        Assert.Empty(occOnly.ColleaguesByDate);
        Assert.Null(occOnly.UserStats);
        Assert.NotEmpty(occOnly.OccupancyByDate);
        Assert.DoesNotContain(occOnlySqls, s => IsSelectFromTable(s, "Users"));
        Assert.All(occOnlySqls.Where(s => IsSelectFromTable(s, "Desks")), s =>
            Assert.Contains("COUNT(*)", s, StringComparison.OrdinalIgnoreCase));

        // 5. UserStats only -> zero Desks and Users queries
        factory.SqlCapture.Clear();
        var statsOnly = await client.GetFromJsonAsync<WorkspaceAnalyticsResponse>(
            $"/api/workspace/analytics?locationId=loc-london&todayDate={today}&selectedDate={selected}&userId=usr-sarah&includeAvailability=false&includeOccupancy=false&includeColleagues=false&includeUserStats=true",
            JsonOptions);
        var statsOnlySqls = factory.SqlCapture.Snapshot();
        Assert.NotNull(statsOnly);
        Assert.Empty(statsOnly.AvailabilityByDate);
        Assert.Empty(statsOnly.OccupancyByDate);
        Assert.Empty(statsOnly.ColleaguesByDate);
        Assert.NotNull(statsOnly.UserStats);
        Assert.DoesNotContain(statsOnlySqls, s => IsSelectFromTable(s, "Desks"));
        Assert.DoesNotContain(statsOnlySqls, s => IsSelectFromTable(s, "Users"));

        // 6. includeUserStats=false even when userId is passed -> userStats is null
        var noStats = await client.GetFromJsonAsync<WorkspaceAnalyticsResponse>(
            $"/api/workspace/analytics?userId=usr-sarah&includeUserStats=false",
            JsonOptions);
        Assert.NotNull(noStats);
        Assert.Null(noStats.UserStats);
    }

    [Fact]
    public async Task GetBookings_WithIncludeDetailsFalse_ReturnsSlimBookingListItemDtoAndPaginationHeaders()
    {
        await factory.EnsureSeededAsync();
        var client = factory.CreateAuthenticatedClient("sarah.chen@acme-corp.internal", role: "employee");

        factory.SqlCapture.Clear();
        using var res = await client.GetAsync("/api/bookings?includeDetails=false&limit=2&offset=0");
        var sqls = factory.SqlCapture.Snapshot();

        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.True(res.Headers.Contains("X-Total-Count"));
        Assert.True(res.Headers.Contains("X-Has-More"));
        Assert.True(res.Headers.Contains("X-Next-Cursor"));

        var bookingSelects = sqls.Where(s => IsSelectFromTable(s, "Bookings") && !s.Contains("COUNT(*)", StringComparison.OrdinalIgnoreCase)).ToList();
        Assert.NotEmpty(bookingSelects);
        foreach (var sql in bookingSelects)
        {
            Assert.DoesNotContain("\"UserEmail\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"Notes\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ApprovalReason\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ReviewNotes\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ReviewedBy\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"ReviewedAt\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"CancelledAt\"", sql, StringComparison.Ordinal);
            Assert.DoesNotContain("\"CheckInAt\"", sql, StringComparison.Ordinal);
        }

        var json = await res.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var items = doc.RootElement.EnumerateArray().ToList();
        Assert.Equal(2, items.Count);

        foreach (var item in items)
        {
            var actualKeys = item.EnumerateObject().Select(p => p.Name).OrderBy(k => k).ToArray();
            Assert.Equal(ExpectedBookingListKeys.OrderBy(k => k).ToArray(), actualKeys);
            foreach (var forbidden in ForbiddenBookingListKeys)
            {
                Assert.False(item.TryGetProperty(forbidden, out _), $"Forbidden property '{forbidden}' leaked.");
            }
        }
    }

    [Fact]
    public async Task GetUsers_OmitsEmailAndBlocksEmailSearchForEmployees_IncludesForAdmins()
    {
        await factory.EnsureSeededAsync();

        var employeeClient = factory.CreateAuthenticatedClient("sarah.chen@acme-corp.internal", role: "employee");
        var adminClient = factory.CreateAuthenticatedClient("elena.rostova@acme-corp.internal", role: "admin");

        // 1. Employee GET /api/users omits "email" from both SQL SELECT and JSON
        factory.SqlCapture.Clear();
        var empJson = await employeeClient.GetStringAsync("/api/users");
        var empSqls = factory.SqlCapture.Snapshot();

        var empUserDataSelects = empSqls
            .Where(s => IsSelectFromTable(s, "Users") &&
                        s.Contains("\"Department\"", StringComparison.Ordinal) &&
                        s.Contains("ORDER BY", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(empUserDataSelects);
        foreach (var sql in empUserDataSelects)
        {
            Assert.DoesNotContain("\"Email\"", sql, StringComparison.Ordinal);
        }

        using (var doc = JsonDocument.Parse(empJson))
        {
            var users = doc.RootElement.EnumerateArray().ToList();
            Assert.NotEmpty(users);
            Assert.All(users, u => Assert.False(u.TryGetProperty("email", out _)));
        }

        // 2. Employee cannot probe/enumerate users by email search
        var empSearchJson = await employeeClient.GetStringAsync("/api/users?search=sarah.chen@acme-corp.internal");
        using (var doc = JsonDocument.Parse(empSearchJson))
        {
            Assert.Empty(doc.RootElement.EnumerateArray());
        }

        // 3. Admin GET /api/users includes "email" and supports email search
        var adminJson = await adminClient.GetStringAsync("/api/users?search=sarah.chen@acme-corp.internal");
        using (var doc = JsonDocument.Parse(adminJson))
        {
            var matches = doc.RootElement.EnumerateArray().ToList();
            var sarah = Assert.Single(matches);
            Assert.Equal("sarah.chen@acme-corp.internal", sarah.GetProperty("email").GetString());
        }
    }

    [Fact]
    public async Task LocationsSummary_SingleFloorFetch_AndTargetedFloorElementsUpdate()
    {
        await factory.EnsureSeededAsync();
        var employeeClient = factory.CreateAuthenticatedClient("sarah.chen@acme-corp.internal", role: "employee");
        var adminClient = factory.CreateAuthenticatedClient("elena.rostova@acme-corp.internal", role: "admin");

        // 1. Full vs includeElements=false have distinct ETags and summary omits "elements"
        using var fullRes = await employeeClient.GetAsync("/api/locations");
        Assert.Equal(HttpStatusCode.OK, fullRes.StatusCode);
        var fullETag = fullRes.Headers.ETag!;

        using var summaryRes = await employeeClient.GetAsync("/api/locations?includeElements=false");
        Assert.Equal(HttpStatusCode.OK, summaryRes.StatusCode);
        var summaryETag = summaryRes.Headers.ETag!;
        Assert.NotEqual(fullETag, summaryETag);

        var summaryJson = await summaryRes.Content.ReadAsStringAsync();
        using (var doc = JsonDocument.Parse(summaryJson))
        {
            foreach (var loc in doc.RootElement.EnumerateArray())
            {
                foreach (var flr in loc.GetProperty("floors").EnumerateArray())
                {
                    Assert.False(flr.TryGetProperty("elements", out _));
                }
            }
        }

        // Conditional 304 on summary endpoint
        using (var condReq = new HttpRequestMessage(HttpMethod.Get, "/api/locations?includeElements=false"))
        {
            condReq.Headers.IfNoneMatch.Add(summaryETag);
            using var notMod = await employeeClient.SendAsync(condReq);
            Assert.Equal(HttpStatusCode.NotModified, notMod.StatusCode);
        }

        // 2. GET /api/locations/{locationId}/floors/{floorId} returns full floor with ETag/304 and 404s
        using var floorRes = await employeeClient.GetAsync("/api/locations/loc-london/floors/flr-ldn-4");
        Assert.Equal(HttpStatusCode.OK, floorRes.StatusCode);
        var floorETag = floorRes.Headers.ETag!;
        var floor = await floorRes.Content.ReadFromJsonAsync<Floor>(JsonOptions);
        Assert.NotNull(floor);
        Assert.Equal("flr-ldn-4", floor.Id);
        Assert.NotEmpty(floor.Zones);
        Assert.NotNull(floor.Elements);
        Assert.NotEmpty(floor.Elements);

        using (var floorCondReq = new HttpRequestMessage(HttpMethod.Get, "/api/locations/loc-london/floors/flr-ldn-4"))
        {
            floorCondReq.Headers.IfNoneMatch.Add(floorETag);
            using var notMod = await employeeClient.SendAsync(floorCondReq);
            Assert.Equal(HttpStatusCode.NotModified, notMod.StatusCode);
        }

        Assert.Equal(HttpStatusCode.NotFound, (await employeeClient.GetAsync("/api/locations/loc-missing/floors/flr-ldn-4")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await employeeClient.GetAsync("/api/locations/loc-london/floors/flr-missing")).StatusCode);

        // 3. PUT /api/locations/{locationId}/floors/{floorId}/elements enforces AdminOnly & 404s
        var siblingBefore = await employeeClient.GetFromJsonAsync<Floor>("/api/locations/loc-london/floors/flr-ldn-3", JsonOptions);
        var newElements = new List<FloorElement>
        {
            new("elem-custom-1", "Quiet Lounge", FloorElementType.Room, 10, 15, 20, 20, "Lounge")
        };

        var forbiddenRes = await employeeClient.PutAsJsonAsync(
            "/api/locations/loc-london/floors/flr-ldn-4/elements",
            new UpdateFloorElementsRequest(newElements),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenRes.StatusCode);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await adminClient.PutAsJsonAsync(
                "/api/locations/loc-missing/floors/flr-ldn-4/elements",
                new UpdateFloorElementsRequest(newElements),
                JsonOptions)).StatusCode);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await adminClient.PutAsJsonAsync(
                "/api/locations/loc-london/floors/flr-missing/elements",
                new UpdateFloorElementsRequest(newElements),
                JsonOptions)).StatusCode);

        // 4. Admin update touches ONLY "Floors" column and leaves sibling floor unchanged
        factory.SqlCapture.Clear();
        var updateRes = await adminClient.PutAsJsonAsync(
            "/api/locations/loc-london/floors/flr-ldn-4/elements",
            new UpdateFloorElementsRequest(newElements),
            JsonOptions);
        var updateSqls = factory.SqlCapture.Snapshot();

        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updatedFloor = await updateRes.Content.ReadFromJsonAsync<Floor>(JsonOptions);
        Assert.NotNull(updatedFloor);
        Assert.Single(updatedFloor.Elements!);
        Assert.Equal("elem-custom-1", updatedFloor.Elements![0].Id);

        var locationUpdates = updateSqls
            .Where(s => s.TrimStart().StartsWith("UPDATE \"Locations\"", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var updateSql = Assert.Single(locationUpdates);
        Assert.Contains("\"Floors\"", updateSql, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Name\"", updateSql, StringComparison.Ordinal);
        Assert.DoesNotContain("\"Address\"", updateSql, StringComparison.Ordinal);
        Assert.DoesNotContain("\"City\"", updateSql, StringComparison.Ordinal);

        var siblingAfter = await employeeClient.GetFromJsonAsync<Floor>("/api/locations/loc-london/floors/flr-ldn-3", JsonOptions);
        Assert.NotNull(siblingBefore);
        Assert.NotNull(siblingAfter);
        Assert.True(FloorValueComparison.AreFloorsEqual([siblingBefore!], [siblingAfter!]));

        // Restore original elements so other tests sharing the fixture stay clean
        await adminClient.PutAsJsonAsync(
            "/api/locations/loc-london/floors/flr-ldn-4/elements",
            new UpdateFloorElementsRequest(floor.Elements ?? []),
            JsonOptions);
    }

    [Fact]
    public void PostgresLocationSqlTemplates_UseTargetedJsonbOperations()
    {
        Assert.Contains("jsonb_set", LocationFloorSqlHelper.PostgresUpdateFloorElementsSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("jsonb_array_elements", LocationFloorSqlHelper.PostgresUpdateFloorElementsSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("WITH ORDINALITY", LocationFloorSqlHelper.PostgresUpdateFloorElementsSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("CAST({2} AS jsonb)", LocationFloorSqlHelper.PostgresUpdateFloorElementsSql, StringComparison.Ordinal);

        Assert.Contains("elem - 'elements'", LocationFloorSqlHelper.PostgresLocationsWithoutElementsSql, StringComparison.Ordinal);
    }
}
