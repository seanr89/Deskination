using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingApi.Models;
using Xunit;

namespace BookingApi.Tests;

public sealed class ManagerEndpointsTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase
    };

    [Fact]
    public async Task ManagerCheckAndEndpoints_ForbidEmployee_AllowManagerAndAdmin()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var managerClient = factory.CreateAuthenticatedClient(
            email: "priya.patel@acme-corp.internal",
            role: "manager");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        Assert.Equal(HttpStatusCode.Forbidden, (await employeeClient.GetAsync("/api/auth/manager-check")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await employeeClient.GetAsync("/api/manager/team")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await employeeClient.GetAsync("/api/manager/team/bookings")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await managerClient.GetAsync("/api/auth/manager-check")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await managerClient.GetAsync("/api/manager/team?date=2026-10-25")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await managerClient.GetAsync("/api/manager/team/bookings?from=2026-10-25&to=2026-10-28")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/auth/manager-check")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/manager/team?date=2026-10-25")).StatusCode);
    }

    [Fact]
    public async Task ManagerTeam_IsStrictlyScopedToDirectReports_WithEmailsAndAttendanceStatus()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        using var managerClient = factory.CreateAuthenticatedClient(
            email: "priya.patel@acme-corp.internal",
            role: "manager");

        var team = await managerClient.GetFromJsonAsync<List<TeamMemberSummaryDto>>(
            "/api/manager/team?date=2026-10-25",
            JsonOptions);

        Assert.NotNull(team);
        // Seeded direct reports of Priya (usr-priya): Sarah Chen & Marcus Vance (NOT David Kim)
        Assert.Equal(2, team.Count);
        Assert.Contains(team, m => m.Id == "usr-sarah" && m.Email == "sarah.chen@acme-corp.internal" && m.AttendanceStatus == "in_office");
        Assert.Contains(team, m => m.Id == "usr-marcus" && m.Email == "marcus.vance@acme-corp.internal" && m.AttendanceStatus == "in_office");
        Assert.DoesNotContain(team, m => m.Id == "usr-david");

        // On 2026-10-27 Marcus has pending_approval, Sarah has no booking (remote)
        var teamOnPendingDate = await managerClient.GetFromJsonAsync<List<TeamMemberSummaryDto>>(
            "/api/manager/team?date=2026-10-27",
            JsonOptions);

        Assert.NotNull(teamOnPendingDate);
        Assert.Contains(teamOnPendingDate, m => m.Id == "usr-marcus" && m.AttendanceStatus == "pending_approval");
        Assert.Contains(teamOnPendingDate, m => m.Id == "usr-sarah" && m.AttendanceStatus == "remote");

        // Manager cannot request another manager's team
        var forbiddenManagerRes = await managerClient.GetAsync("/api/manager/team?managerId=usr-admin-elena");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenManagerRes.StatusCode);

        // Manager cannot filter team bookings by someone outside their team
        var forbiddenUserBookings = await managerClient.GetAsync("/api/manager/team/bookings?userId=usr-david&from=2026-10-25&to=2026-10-28");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenUserBookings.StatusCode);
    }

    [Fact]
    public async Task DirectoryAndUserById_RespectManagerDirectReportEmailPrivacy()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        using var managerClient = factory.CreateAuthenticatedClient(
            email: "priya.patel@acme-corp.internal",
            role: "manager");

        // Direct report email visible
        var sarah = await managerClient.GetFromJsonAsync<UserDirectoryItemDto>("/api/users/usr-sarah", JsonOptions);
        Assert.NotNull(sarah);
        Assert.Equal("sarah.chen@acme-corp.internal", sarah.Email);

        // Non-report email stripped
        var david = await managerClient.GetFromJsonAsync<UserDirectoryItemDto>("/api/users/usr-david", JsonOptions);
        Assert.NotNull(david);
        Assert.Null(david.Email);

        // Directory returns email ONLY for direct reports when caller is manager
        var directory = await managerClient.GetFromJsonAsync<List<UserDirectoryItemDto>>("/api/users", JsonOptions);
        Assert.NotNull(directory);
        Assert.Equal("sarah.chen@acme-corp.internal", directory.First(u => u.Id == "usr-sarah").Email);
        Assert.Equal("marcus.vance@acme-corp.internal", directory.First(u => u.Id == "usr-marcus").Email);
        Assert.Null(directory.First(u => u.Id == "usr-david").Email);
        Assert.Null(directory.First(u => u.Id == "usr-admin-elena").Email);
    }

    [Fact]
    public async Task PutUsersMe_CannotSelfElevateToManagerOrChangeManagerId()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        var response = await employeeClient.PutAsJsonAsync(
            "/api/users/me",
            new UpsertUserRequest(
                Name: "Sarah Chen",
                Email: "sarah.chen@acme-corp.internal",
                Role: Role.Manager,
                Department: "Frontend Engineering",
                JobTitle: "Senior Staff Engineer"),
            JsonOptions);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var updated = await response.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(updated);
        Assert.Equal(Role.Employee, updated.Role);
        Assert.Equal("usr-priya", updated.ManagerId);
    }

    [Fact]
    public async Task PatchUserManager_AdminCanAssignAndClear_EmployeeForbidden()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var employeeAttempt = await employeeClient.PatchAsJsonAsync(
            "/api/users/usr-david/manager",
            new UpdateUserManagerRequest("usr-priya"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, employeeAttempt.StatusCode);

        // Self-management rejected
        var selfAttempt = await adminClient.PatchAsJsonAsync(
            "/api/users/usr-priya/manager",
            new UpdateUserManagerRequest("usr-priya"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, selfAttempt.StatusCode);

        // Unknown manager rejected
        var missingAttempt = await adminClient.PatchAsJsonAsync(
            "/api/users/usr-david/manager",
            new UpdateUserManagerRequest("usr-does-not-exist"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, missingAttempt.StatusCode);

        // Admin reassigns David to Priya
        var assignRes = await adminClient.PatchAsJsonAsync(
            "/api/users/usr-david/manager",
            new UpdateUserManagerRequest("usr-priya"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, assignRes.StatusCode);
        var assignedUser = await assignRes.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(assignedUser);
        Assert.Equal("usr-priya", assignedUser.ManagerId);

        // Admin clears David's manager
        var clearRes = await adminClient.PatchAsJsonAsync(
            "/api/users/usr-david/manager",
            new UpdateUserManagerRequest(null),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, clearRes.StatusCode);
        var clearedUser = await clearRes.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(clearedUser);
        Assert.Null(clearedUser.ManagerId);
    }

    [Fact]
    public async Task ManagerRole_RecognizedFromDatabaseWithoutManagerJwtClaim()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        // Seeded usr-priya has Role.Manager in DB even if JWT claim says employee
        using var priyaDbManagerClient = factory.CreateAuthenticatedClient(
            email: "priya.patel@acme-corp.internal",
            role: "employee");

        var checkRes = await priyaDbManagerClient.GetAsync("/api/auth/manager-check");
        Assert.Equal(HttpStatusCode.OK, checkRes.StatusCode);

        var team = await priyaDbManagerClient.GetFromJsonAsync<List<TeamMemberSummaryDto>>(
            "/api/manager/team?date=2026-10-25",
            JsonOptions);
        Assert.NotNull(team);
        Assert.Equal(2, team.Count);
    }

    [Fact]
    public async Task ManagerTeamBookings_ReturnsBoundedDirectReportBookings()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        using var managerClient = factory.CreateAuthenticatedClient(
            email: "priya.patel@acme-corp.internal",
            role: "manager");

        var bookings = await managerClient.GetFromJsonAsync<List<TeamBookingItemDto>>(
            "/api/manager/team/bookings?from=2026-10-25&to=2026-10-28",
            JsonOptions);

        Assert.NotNull(bookings);
        Assert.NotEmpty(bookings);
        Assert.All(bookings, b => Assert.Contains(b.UserId, new[] { "usr-sarah", "usr-marcus" }));
        Assert.DoesNotContain(bookings, b => b.UserId == "usr-david");
        Assert.DoesNotContain(bookings, b => b.UserId == "usr-priya");
    }
}
