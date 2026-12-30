using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BookingApi.Tests;

public sealed class BookingApiIntegrationTests
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase
    };

    private static string FutureUtcDate(int daysFromToday) =>
        BookingDomainRules.GetTodayUtcDate()
            .AddDays(daysFromToday)
            .ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    [Fact]
    public async Task GetHealth_ReturnsLightweightReadinessWithoutLeakingMetadataOrCounts()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("healthy", payload.GetProperty("status").GetString());
        Assert.Equal("booking-api", payload.GetProperty("service").GetString());
        Assert.True(payload.GetProperty("databaseConnected").GetBoolean());

        Assert.False(payload.TryGetProperty("counts", out _));
        Assert.False(payload.TryGetProperty("firebaseProjectId", out _));
        Assert.False(payload.TryGetProperty("environment", out _));
        Assert.False(payload.TryGetProperty("databaseProvider", out _));
        Assert.False(payload.TryGetProperty("databaseConfigured", out _));
    }

    [Fact]
    public async Task GetDiagnostics_EnforcesAdminOnly_AndReturnsCountsAndMetadata()
    {
        await using var factory = new TestWebApplicationFactory();
        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var forbiddenResponse = await employeeClient.GetAsync("/api/diagnostics");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenResponse.StatusCode);

        var adminResponse = await adminClient.GetAsync("/api/diagnostics");
        Assert.Equal(HttpStatusCode.OK, adminResponse.StatusCode);

        var payload = await adminResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("healthy", payload.GetProperty("status").GetString());
        Assert.Equal("booking-api", payload.GetProperty("service").GetString());
        Assert.Equal("officewho-53cec", payload.GetProperty("firebaseProjectId").GetString());
        Assert.True(payload.GetProperty("databaseConnected").GetBoolean());
        Assert.False(string.IsNullOrWhiteSpace(payload.GetProperty("databaseProvider").GetString()));

        var counts = payload.GetProperty("counts");
        Assert.Equal(DeskinationSeeder.InitialUsers.Count, counts.GetProperty("users").GetInt32());
        Assert.Equal(DeskinationSeeder.InitialLocations.Count, counts.GetProperty("locations").GetInt32());
        Assert.Equal(DeskinationSeeder.InitialDesks.Count, counts.GetProperty("desks").GetInt32());
        Assert.Equal(DeskinationSeeder.InitialBookings.Count, counts.GetProperty("bookings").GetInt32());
    }

    [Theory]
    [InlineData("/api/auth/owner-check")]
    [InlineData("/api/diagnostics")]
    [InlineData("/api/locations")]
    [InlineData("/api/desks")]
    [InlineData("/api/bookings")]
    [InlineData("/api/users")]
    [InlineData("/api/users/me")]
    public async Task ProtectedEndpoints_WhenUnauthenticated_Return401Unauthorized(string endpoint)
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        var response = await client.GetAsync(endpoint);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task PutUsersMe_UpsertsAndReturnsCanonicalUserProfile()
    {
        await using var factory = new TestWebApplicationFactory();

        // 1. Existing seeded user (Sarah Chen)
        using var sarahClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee",
            uid: "uid-sarah-123");

        var sarahUpsert = new UpsertUserRequest(
            Name: "Sarah Chen",
            Email: "sarah.chen@acme-corp.internal",
            Department: "Frontend Engineering",
            JobTitle: "Senior Staff Engineer",
            AvatarColor: "bg-emerald-600"
        );

        var sarahResponse = await sarahClient.PutAsJsonAsync("/api/users/me", sarahUpsert, JsonOptions);
        Assert.Equal(HttpStatusCode.OK, sarahResponse.StatusCode);

        var sarahProfile = await sarahResponse.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(sarahProfile);
        Assert.Equal("usr-sarah", sarahProfile.Id);
        Assert.Equal("Sarah Chen", sarahProfile.Name);
        Assert.Equal("sarah.chen@acme-corp.internal", sarahProfile.Email);
        Assert.Equal(Role.Employee, sarahProfile.Role);
        Assert.Equal("Frontend Engineering", sarahProfile.Department);

        // 2. Brand-new Firebase user not in seed data
        using var newUserClient = factory.CreateAuthenticatedClient(
            email: "alex.rivera@acme-corp.internal",
            role: "employee",
            uid: "firebase-alex-999",
            displayName: "Alex Rivera");

        var newUserUpsert = new UpsertUserRequest(
            Name: "Alex Rivera",
            Email: "alex.rivera@acme-corp.internal",
            Department: "Cloud Platform",
            JobTitle: "Site Reliability Engineer",
            AvatarColor: "bg-cyan-600"
        );

        var newUserResponse = await newUserClient.PutAsJsonAsync("/api/users/me", newUserUpsert, JsonOptions);
        Assert.Equal(HttpStatusCode.OK, newUserResponse.StatusCode);

        var newUserProfile = await newUserResponse.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(newUserProfile);
        Assert.Equal("usr-firebase-alex-999", newUserProfile.Id);
        Assert.Equal("Alex Rivera", newUserProfile.Name);
        Assert.Equal("alex.rivera@acme-corp.internal", newUserProfile.Email);
        Assert.Equal(Role.Employee, newUserProfile.Role);
        Assert.Equal("Cloud Platform", newUserProfile.Department);
    }

    [Fact]
    public async Task GetWorkspaceCollections_ReturnsSeededDataWithCamelCaseAndSnakeCaseEnums()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        // 1. GET /api/locations
        var locationsRes = await client.GetAsync("/api/locations");
        Assert.Equal(HttpStatusCode.OK, locationsRes.StatusCode);
        var locationsJson = await locationsRes.Content.ReadAsStringAsync();
        Assert.Contains("\"advanceBookingDaysLimit\":", locationsJson);
        Assert.Contains("\"locationId\":\"loc-london\"", locationsJson);
        var locations = JsonSerializer.Deserialize<List<Location>>(locationsJson, JsonOptions);
        Assert.NotNull(locations);
        Assert.Equal(3, locations.Count);

        // 2. GET /api/desks
        var desksRes = await client.GetAsync("/api/desks");
        Assert.Equal(HttpStatusCode.OK, desksRes.StatusCode);
        var desksJson = await desksRes.Content.ReadAsStringAsync();
        Assert.Contains("\"deskType\":\"quiet_booth\"", desksJson);
        Assert.Contains("\"deskType\":\"dual_screen\"", desksJson);
        Assert.Contains("\"deskType\":\"window_view\"", desksJson);
        Assert.Contains("\"allocationType\":\"requires_approval\"", desksJson);
        Assert.Contains("\"allocationType\":\"designated\"", desksJson);
        var desks = JsonSerializer.Deserialize<List<Desk>>(desksJson, JsonOptions);
        Assert.NotNull(desks);
        Assert.Equal(DeskinationSeeder.InitialDesks.Count, desks.Count);

        // 3. GET /api/bookings
        var bookingsRes = await client.GetAsync("/api/bookings");
        Assert.Equal(HttpStatusCode.OK, bookingsRes.StatusCode);
        var bookingsJson = await bookingsRes.Content.ReadAsStringAsync();
        Assert.Contains("\"slot\":\"full_day\"", bookingsJson);
        Assert.Contains("\"slot\":\"morning\"", bookingsJson);
        Assert.Contains("\"slot\":\"afternoon\"", bookingsJson);
        Assert.Contains("\"status\":\"checked_in\"", bookingsJson);
        Assert.Contains("\"status\":\"pending_approval\"", bookingsJson);
        Assert.Contains("\"status\":\"confirmed\"", bookingsJson);
        var bookings = JsonSerializer.Deserialize<List<Booking>>(bookingsJson, JsonOptions);
        Assert.NotNull(bookings);
        Assert.Equal(DeskinationSeeder.InitialBookings.Count, bookings.Count);

        // 4. GET /api/users
        var usersRes = await client.GetAsync("/api/users");
        Assert.Equal(HttpStatusCode.OK, usersRes.StatusCode);
        var usersJson = await usersRes.Content.ReadAsStringAsync();
        Assert.Contains("\"role\":\"employee\"", usersJson);
        Assert.Contains("\"role\":\"admin\"", usersJson);
        var users = JsonSerializer.Deserialize<List<User>>(usersJson, JsonOptions);
        Assert.NotNull(users);
        Assert.Equal(DeskinationSeeder.InitialUsers.Count, users.Count);
    }

    [Fact]
    public async Task PostBookings_EnforcesSlotConflictRulesAndRequiresApprovalPolicy()
    {
        await using var factory = new TestWebApplicationFactory();

        using var sarahClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var marcusClient = factory.CreateAuthenticatedClient(
            email: "marcus.vance@acme-corp.internal",
            role: "employee");
        using var priyaClient = factory.CreateAuthenticatedClient(
            email: "priya.patel@acme-corp.internal",
            role: "employee");

        var testDate = FutureUtcDate(2);
        const string unreservedDeskId = "desk-ldn-401";

        // 1. Morning booking on unreserved desk by Sarah succeeds with Confirmed status
        var morningBookingReq = new CreateBookingRequest(
            DeskId: unreservedDeskId,
            Date: testDate,
            Slot: SlotType.Morning,
            Notes: "Morning deep focus session"
        );
        var morningRes = await sarahClient.PostAsJsonAsync("/api/bookings", morningBookingReq, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, morningRes.StatusCode);

        var morningAction = await morningRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions);
        Assert.NotNull(morningAction);
        Assert.True(morningAction.Success);
        Assert.NotNull(morningAction.Booking);
        Assert.Equal(BookingStatus.Confirmed, morningAction.Booking.Status);
        Assert.Equal(SlotType.Morning, morningAction.Booking.Slot);

        // 2. Full-day booking on the same desk & date by Marcus conflicts with Morning (409 Conflict)
        var fullDayConflictReq = new CreateBookingRequest(
            DeskId: unreservedDeskId,
            Date: testDate,
            Slot: SlotType.FullDay
        );
        var fullDayConflictRes = await marcusClient.PostAsJsonAsync("/api/bookings", fullDayConflictReq, JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, fullDayConflictRes.StatusCode);

        // 3. Afternoon booking on the same desk & date by Marcus coexists with Morning (201 Created)
        var afternoonBookingReq = new CreateBookingRequest(
            DeskId: unreservedDeskId,
            Date: testDate,
            Slot: SlotType.Afternoon,
            Notes: "Afternoon design pairing"
        );
        var afternoonRes = await marcusClient.PostAsJsonAsync("/api/bookings", afternoonBookingReq, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, afternoonRes.StatusCode);

        var afternoonAction = await afternoonRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions);
        Assert.NotNull(afternoonAction?.Booking);
        Assert.Equal(BookingStatus.Confirmed, afternoonAction.Booking.Status);
        Assert.Equal(SlotType.Afternoon, afternoonAction.Booking.Slot);

        // 4. Booking a requires_approval desk (desk-ldn-420) by an employee creates a pending_approval booking
        var approvalDeskReq = new CreateBookingRequest(
            DeskId: "desk-ldn-420",
            Date: testDate,
            Slot: SlotType.FullDay,
            ApprovalReason: "Hosting architecture review with external partner"
        );
        var approvalRes = await priyaClient.PostAsJsonAsync("/api/bookings", approvalDeskReq, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, approvalRes.StatusCode);

        var approvalAction = await approvalRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions);
        Assert.NotNull(approvalAction?.Booking);
        Assert.Equal(BookingStatus.PendingApproval, approvalAction.Booking.Status);
        Assert.Equal("Hosting architecture review with external partner", approvalAction.Booking.ApprovalReason);
    }

    [Fact]
    public async Task ApproveAndRejectBookings_EnforceAdminOnlyPolicyAndTransitionStatus()
    {
        await using var factory = new TestWebApplicationFactory();

        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        // 1. Employee attempting to approve or reject seeded pending booking "bkg-pending-1" gets 403 Forbidden
        var forbiddenApprove = await employeeClient.PostAsJsonAsync(
            "/api/bookings/bkg-pending-1/approve",
            new ApproveBookingRequest("Employee self-approve attempt"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenApprove.StatusCode);

        var forbiddenReject = await employeeClient.PostAsJsonAsync(
            "/api/bookings/bkg-pending-1/reject",
            new RejectBookingRequest("Employee reject attempt"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenReject.StatusCode);

        // 2. Admin approves "bkg-pending-1" -> 200 OK and Status = Confirmed
        var adminApprove = await adminClient.PostAsJsonAsync(
            "/api/bookings/bkg-pending-1/approve",
            new ApproveBookingRequest("Approved for client design review"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, adminApprove.StatusCode);

        var approvedBooking = await adminApprove.Content.ReadFromJsonAsync<Booking>(JsonOptions);
        Assert.NotNull(approvedBooking);
        Assert.Equal(BookingStatus.Confirmed, approvedBooking.Status);
        Assert.Equal("Elena Rostova", approvedBooking.ReviewedBy);
        Assert.Equal("Approved for client design review", approvedBooking.ReviewNotes);
        Assert.NotNull(approvedBooking.ReviewedAt);

        // 3. Create another pending request and have Admin reject it -> 200 OK and Status = Rejected
        var newPendingRes = await employeeClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-422",
                Date: FutureUtcDate(3),
                Slot: SlotType.FullDay,
                ApprovalReason: "Need 5K2K display for demo"
            ),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, newPendingRes.StatusCode);
        var createdPending = (await newPendingRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;
        Assert.Equal(BookingStatus.PendingApproval, createdPending.Status);

        var adminReject = await adminClient.PostAsJsonAsync(
            $"/api/bookings/{createdPending.Id}/reject",
            new RejectBookingRequest("Reserved for visiting executive team"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, adminReject.StatusCode);

        var rejectedBooking = await adminReject.Content.ReadFromJsonAsync<Booking>(JsonOptions);
        Assert.NotNull(rejectedBooking);
        Assert.Equal(BookingStatus.Rejected, rejectedBooking.Status);
        Assert.Equal("Elena Rostova", rejectedBooking.ReviewedBy);
        Assert.Equal("Reserved for visiting executive team", rejectedBooking.ReviewNotes);
        Assert.NotNull(rejectedBooking.ReviewedAt);
    }

    [Fact]
    public async Task CheckInAndCancelBooking_TransitionBookingStatusesProperly()
    {
        await using var factory = new TestWebApplicationFactory();
        using var sarahClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        // Create a new booking for Sarah
        var createRes = await sarahClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-403",
                Date: FutureUtcDate(4),
                Slot: SlotType.FullDay,
                Notes: "Component library accessibility audit"
            ),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var createdBooking = (await createRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;
        Assert.Equal(BookingStatus.Confirmed, createdBooking.Status);

        // 1. Check-in to the booking -> Status = CheckedIn, CheckInAt populated
        var checkInRes = await sarahClient.PostAsync($"/api/bookings/{createdBooking.Id}/check-in", null);
        Assert.Equal(HttpStatusCode.OK, checkInRes.StatusCode);

        var checkedInBooking = await checkInRes.Content.ReadFromJsonAsync<Booking>(JsonOptions);
        Assert.NotNull(checkedInBooking);
        Assert.Equal(BookingStatus.CheckedIn, checkedInBooking.Status);
        Assert.False(string.IsNullOrWhiteSpace(checkedInBooking.CheckInAt));

        // 2. Cancel the booking -> Status = Cancelled, CancelledAt populated, reason recorded
        var cancelRes = await sarahClient.PostAsJsonAsync(
            $"/api/bookings/{createdBooking.Id}/cancel",
            new CancelBookingRequest("Leaving early for dentist appointment"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);

        var cancelledBooking = await cancelRes.Content.ReadFromJsonAsync<Booking>(JsonOptions);
        Assert.NotNull(cancelledBooking);
        Assert.Equal(BookingStatus.Cancelled, cancelledBooking.Status);
        Assert.False(string.IsNullOrWhiteSpace(cancelledBooking.CancelledAt));
        Assert.Contains("Leaving early for dentist appointment", cancelledBooking.Notes);
    }

    [Fact]
    public async Task CorsPolicy_AllowsConfiguredDefaultOriginsAndRejectsUnlistedOrigins()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var allowedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        allowedRequest.Headers.Add("Origin", "http://localhost:3000");

        var allowedResponse = await client.SendAsync(allowedRequest);
        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        Assert.True(allowedResponse.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedHeaders));
        Assert.Contains("http://localhost:3000", allowedHeaders);

        using var unlistedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        unlistedRequest.Headers.Add("Origin", "https://untrusted.example.com");

        var unlistedResponse = await client.SendAsync(unlistedRequest);
        Assert.Equal(HttpStatusCode.OK, unlistedResponse.StatusCode);
        Assert.False(unlistedResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task CorsPolicy_WhenOverriddenInConfiguration_AllowsConfiguredOriginsAndRejectsUnlisted()
    {
        await using var baseFactory = new TestWebApplicationFactory();
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
            builder.UseSetting(
                "Cors:AllowedOrigins",
                "https://deskination.azurestaticapps.net, https://staging.azurestaticapps.net/"));
        using var client = factory.CreateClient();

        using var allowedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        allowedRequest.Headers.Add("Origin", "https://deskination.azurestaticapps.net");

        var allowedResponse = await client.SendAsync(allowedRequest);
        Assert.Equal(HttpStatusCode.OK, allowedResponse.StatusCode);
        Assert.True(allowedResponse.Headers.TryGetValues("Access-Control-Allow-Origin", out var allowedHeaders));
        Assert.Contains("https://deskination.azurestaticapps.net", allowedHeaders);

        using var preflightRequest = new HttpRequestMessage(HttpMethod.Options, "/api/health");
        preflightRequest.Headers.Add("Origin", "https://staging.azurestaticapps.net");
        preflightRequest.Headers.Add("Access-Control-Request-Method", "GET");

        var preflightResponse = await client.SendAsync(preflightRequest);
        Assert.Equal(HttpStatusCode.NoContent, preflightResponse.StatusCode);
        Assert.True(preflightResponse.Headers.TryGetValues("Access-Control-Allow-Origin", out var preflightHeaders));
        Assert.Contains("https://staging.azurestaticapps.net", preflightHeaders);

        using var unlistedRequest = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        unlistedRequest.Headers.Add("Origin", "https://untrusted.example.com");

        var unlistedResponse = await client.SendAsync(unlistedRequest);
        Assert.Equal(HttpStatusCode.OK, unlistedResponse.StatusCode);
        Assert.False(unlistedResponse.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task ForwardedHeaders_WithReverseProxyHeaders_AreAcceptedByHealthEndpoint()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateClient();

        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/health");
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-For", "203.0.113.10");

        var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("healthy", payload.GetProperty("status").GetString());
    }

    [Fact]
    public async Task LocationOccupancyAndColleagues_ExcludeRejectedAndCancelledBookings_AndDefaultToTodayUtc()
    {
        await using var factory = new TestWebApplicationFactory();
        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var testDate = FutureUtcDate(5);

        // 1. Create a pending approval request on desk-ldn-420 and reject it
        var pendingRes = await employeeClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-420",
                Date: testDate,
                Slot: SlotType.FullDay,
                ApprovalReason: "Rejected booking occupancy check"
            ),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, pendingRes.StatusCode);
        var pendingBooking = (await pendingRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;

        var rejectRes = await adminClient.PostAsJsonAsync(
            $"/api/bookings/{pendingBooking.Id}/reject",
            new RejectBookingRequest("Not available"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);

        // 2. Occupancy and colleagues on testDate must exclude the rejected booking
        var occupancyRes = await employeeClient.GetFromJsonAsync<LocationOccupancyResponse>(
            $"/api/locations/loc-london/occupancy?date={testDate}",
            JsonOptions);
        Assert.NotNull(occupancyRes);
        Assert.Equal(0, occupancyRes.Booked);
        Assert.Equal(0, occupancyRes.Rate);

        var colleaguesRes = await employeeClient.GetFromJsonAsync<List<ColleaguePresenceDto>>(
            $"/api/locations/loc-london/colleagues?date={testDate}",
            JsonOptions);
        Assert.NotNull(colleaguesRes);
        Assert.Empty(colleaguesRes);

        // 3. When date is omitted, endpoints use today's UTC date rather than hardcoded "2026-10-25"
        var todayUtc = BookingDomainRules.GetTodayUtcDateString();
        if (todayUtc != "2026-10-25")
        {
            var seededOldBookingIds = DeskinationSeeder.InitialBookings
                .Where(b => b.Date == "2026-10-25")
                .Select(b => b.Id)
                .ToHashSet(StringComparer.Ordinal);

            var defaultColleagues = await employeeClient.GetFromJsonAsync<List<ColleaguePresenceDto>>(
                "/api/locations/loc-london/colleagues",
                JsonOptions);
            Assert.NotNull(defaultColleagues);
            Assert.DoesNotContain(defaultColleagues, c => seededOldBookingIds.Contains(c.Id));

            var defaultAvail = await employeeClient.GetFromJsonAsync<SlotAvailability>(
                "/api/desks/desk-ldn-401/availability",
                JsonOptions);
            Assert.NotNull(defaultAvail);
            Assert.True(defaultAvail.FullDay);
        }
    }

    [Fact]
    public async Task PutUsersMe_PreventsRoleElevationWhenEmployeeSpoofsAdminEmailOrId()
    {
        await using var factory = new TestWebApplicationFactory();
        using var attackerClient = factory.CreateAuthenticatedClient(
            email: "attacker.user@acme-corp.internal",
            role: "employee",
            uid: "uid-attacker-777",
            displayName: "Attacker User");

        // Attempt to match seeded admin Elena Rostova by supplying her Id, Email, and Admin role in the body
        var spoofedRequest = new UpsertUserRequest(
            Id: "usr-admin-elena",
            Name: "Spoofed Admin",
            Email: "elena.rostova@acme-corp.internal",
            Role: Role.Admin,
            Department: "Workplace Operations",
            JobTitle: "Fake Admin"
        );

        var response = await attackerClient.PutAsJsonAsync("/api/users/me", spoofedRequest, JsonOptions);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var profile = await response.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(profile);
        Assert.Equal("usr-uid-attacker-777", profile.Id);
        Assert.Equal("attacker.user@acme-corp.internal", profile.Email);
        Assert.Equal(Role.Employee, profile.Role);

        // Verify non-admin caller cannot see admin email via GET /api/users/{id}
        var elenaForAttacker = await attackerClient.GetFromJsonAsync<UserDirectoryItemDto>("/api/users/usr-admin-elena", JsonOptions);
        Assert.NotNull(elenaForAttacker);
        Assert.Equal("Elena Rostova", elenaForAttacker.Name);
        Assert.Null(elenaForAttacker.Email);
        Assert.Equal(Role.Admin, elenaForAttacker.Role);

        // Verify seeded admin Elena Rostova was not overwritten (full email visible to admin)
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");
        var elenaRes = await adminClient.GetFromJsonAsync<User>("/api/users/usr-admin-elena", JsonOptions);
        Assert.NotNull(elenaRes);
        Assert.Equal("Elena Rostova", elenaRes.Name);
        Assert.Equal("elena.rostova@acme-corp.internal", elenaRes.Email);
        Assert.Equal(Role.Admin, elenaRes.Role);
    }

    [Fact]
    public async Task BookingStatusTransitions_EnforceValidSourceStatusesAndApproveSlotConflicts()
    {
        await using var factory = new TestWebApplicationFactory();
        using var sarahClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var marcusClient = factory.CreateAuthenticatedClient(
            email: "marcus.vance@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var testDate = FutureUtcDate(6);

        // 1. Create a pending_approval request (Morning on desk-ldn-420)
        var pendingCreate = await sarahClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-420",
                Date: testDate,
                Slot: SlotType.Morning,
                ApprovalReason: "Morning workshop"
            ),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, pendingCreate.StatusCode);
        var pendingBooking = (await pendingCreate.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;

        // Cannot check-in to a pending_approval booking
        var invalidPendingCheckIn = await sarahClient.PostAsync($"/api/bookings/{pendingBooking.Id}/check-in", null);
        Assert.Equal(HttpStatusCode.BadRequest, invalidPendingCheckIn.StatusCode);

        // 2. Reject the pending booking, then verify re-rejecting, approving, cancelling, or checking in fails with 400
        var rejectRes = await adminClient.PostAsJsonAsync(
            $"/api/bookings/{pendingBooking.Id}/reject",
            new RejectBookingRequest("Declined"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);

        var reRejectRes = await adminClient.PostAsJsonAsync(
            $"/api/bookings/{pendingBooking.Id}/reject",
            new RejectBookingRequest("Declined again"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, reRejectRes.StatusCode);

        var approveRejectedRes = await adminClient.PostAsJsonAsync(
            $"/api/bookings/{pendingBooking.Id}/approve",
            new ApproveBookingRequest("Try approving rejected"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, approveRejectedRes.StatusCode);

        var cancelRejectedRes = await sarahClient.PostAsJsonAsync(
            $"/api/bookings/{pendingBooking.Id}/cancel",
            new CancelBookingRequest("Try cancelling rejected"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, cancelRejectedRes.StatusCode);

        var checkInRejectedRes = await sarahClient.PostAsync($"/api/bookings/{pendingBooking.Id}/check-in", null);
        Assert.Equal(HttpStatusCode.BadRequest, checkInRejectedRes.StatusCode);

        // 3. Create a confirmed booking, check in once (200), verify second check-in fails (400),
        //    cancel once (200), and verify second cancel fails (400) without duplicating notes
        var confirmedCreate = await sarahClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-401",
                Date: testDate,
                Slot: SlotType.FullDay,
                Notes: "Initial note"
            ),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, confirmedCreate.StatusCode);
        var confirmedBooking = (await confirmedCreate.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;

        // Approving an already Confirmed booking fails with 400
        var approveConfirmedRes = await adminClient.PostAsJsonAsync(
            $"/api/bookings/{confirmedBooking.Id}/approve",
            new ApproveBookingRequest("Already confirmed"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, approveConfirmedRes.StatusCode);

        var firstCheckIn = await sarahClient.PostAsync($"/api/bookings/{confirmedBooking.Id}/check-in", null);
        Assert.Equal(HttpStatusCode.OK, firstCheckIn.StatusCode);

        var secondCheckIn = await sarahClient.PostAsync($"/api/bookings/{confirmedBooking.Id}/check-in", null);
        Assert.Equal(HttpStatusCode.BadRequest, secondCheckIn.StatusCode);

        var firstCancel = await sarahClient.PostAsJsonAsync(
            $"/api/bookings/{confirmedBooking.Id}/cancel",
            new CancelBookingRequest("First cancel reason"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, firstCancel.StatusCode);

        var secondCancel = await sarahClient.PostAsJsonAsync(
            $"/api/bookings/{confirmedBooking.Id}/cancel",
            new CancelBookingRequest("Duplicate cancel reason"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, secondCancel.StatusCode);

        // 4. Approve slot conflict check:
        //    Marcus submits a pending Morning request on desk-ldn-420 for 2026-12-04,
        //    and also books confirmed Morning on desk-ldn-401 for 2026-12-04 after cancelling/or via another user conflict
        var conflictDate = FutureUtcDate(7);
        var marcusPendingRes = await marcusClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-420",
                Date: conflictDate,
                Slot: SlotType.Morning,
                ApprovalReason: "Morning client call"
            ),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, marcusPendingRes.StatusCode);
        var marcusPending = (await marcusPendingRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;

        // Admin books Afternoon on desk-ldn-420, then updates it to FullDay? No, PUT checks active conflicts.
        // Instead, Sarah submits an Afternoon booking on desk-ldn-402, and Marcus books Afternoon on desk-ldn-401,
        // then we test user/desk conflict when Marcus's pending booking is updated or when another booking conflicts.
        // Wait: if Marcus cancels marcusPending? No, if marcusPending is PendingApproval, how can a desk conflict arise?
        // Admin creates a new booking or updates an inactive booking? Wait: PUT /api/bookings/{id} only checked conflicts when targetSlot != existing.Slot && IsActiveBooking(existing.Status)!
        // Or in a test we can seed/create an overlapping booking via DbContext to simulate concurrent booking creation before approval!
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Bookings.Add(new Booking(
                Id: "bkg-concurrent-conflict",
                DeskId: "desk-ldn-420",
                DeskCode: "LDN-420",
                DeskName: "Desk 420",
                LocationId: "loc-london",
                LocationName: "London HQ",
                FloorId: "flr-ldn-4",
                FloorName: "Level 4",
                UserId: "usr-sarah",
                UserName: "Sarah Chen",
                UserEmail: "sarah.chen@acme-corp.internal",
                UserDepartment: "Frontend Engineering",
                Date: conflictDate,
                Slot: SlotType.FullDay,
                Status: BookingStatus.Confirmed,
                CreatedAt: DateTimeOffset.UtcNow.ToString("O")
            ));
            await db.SaveChangesAsync();
        }

        var approveConflictRes = await adminClient.PostAsJsonAsync(
            $"/api/bookings/{marcusPending.Id}/approve",
            new ApproveBookingRequest("Should conflict with concurrent booking"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, approveConflictRes.StatusCode);
    }

    [Fact]
    public async Task DeleteDesk_CascadesDeletionToAssociatedBookings()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        // Verify desk-ldn-404 has seeded bookings prior to deletion
        var beforeBookings = await adminClient.GetFromJsonAsync<List<Booking>>(
            "/api/bookings?deskId=desk-ldn-404",
            JsonOptions);
        Assert.NotNull(beforeBookings);
        Assert.NotEmpty(beforeBookings);

        var deleteRes = await adminClient.DeleteAsync("/api/desks/desk-ldn-404");
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        var afterBookings = await adminClient.GetFromJsonAsync<List<Booking>>(
            "/api/bookings?deskId=desk-ldn-404",
            JsonOptions);
        Assert.NotNull(afterBookings);
        Assert.Empty(afterBookings);

        // Unrelated desks and bookings remain intact
        var otherDeskRes = await adminClient.GetAsync("/api/desks/desk-ldn-401");
        Assert.Equal(HttpStatusCode.OK, otherDeskRes.StatusCode);

        // Deleting a nonexistent desk returns 404
        var missingRes = await adminClient.DeleteAsync("/api/desks/desk-does-not-exist");
        Assert.Equal(HttpStatusCode.NotFound, missingRes.StatusCode);
    }

    [Fact]
    public async Task GetEndpoints_SqlFilters_FilterBookingsDesksAndUsersAccurately()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        // 1. GET /api/bookings with date range, status, slot, and case-insensitive search (including ApprovalReason)
        var filteredBookings = await client.GetFromJsonAsync<List<Booking>>(
            "/api/bookings?locationId=loc-london&startDate=2026-10-25&endDate=2026-10-28&status=PendingApproval&slot=FullDay&search=PROTOTYPE",
            JsonOptions);
        Assert.NotNull(filteredBookings);
        var pendingMatch = Assert.Single(filteredBookings);
        Assert.Equal("bkg-pending-1", pendingMatch.Id);

        // 2. GET /api/desks with allocationType=Unreserved (includes null allocationType) and Equipment search
        var unreservedWithStudioDisplay = await client.GetFromJsonAsync<List<Desk>>(
            "/api/desks?locationId=loc-london&floorId=flr-ldn-4&allocationType=Unreserved&status=Active&search=studio%20display",
            JsonOptions);
        Assert.NotNull(unreservedWithStudioDisplay);
        var studioDesk = Assert.Single(unreservedWithStudioDisplay);
        Assert.Equal("desk-ldn-405", studioDesk.Id);

        // 3. GET /api/desks with status=Maintenance
        var maintDesks = await client.GetFromJsonAsync<List<Desk>>(
            "/api/desks?status=Maintenance",
            JsonOptions);
        Assert.NotNull(maintDesks);
        var maintDesk = Assert.Single(maintDesks);
        Assert.Equal("desk-ldn-413", maintDesk.Id);

        // 4. GET /api/users with department, role, and search
        var filteredUsers = await client.GetFromJsonAsync<List<User>>(
            "/api/users?department=workplace%20operations&role=Admin&search=rostova",
            JsonOptions);
        Assert.NotNull(filteredUsers);
        var adminMatch = Assert.Single(filteredUsers);
        Assert.Equal("usr-admin-elena", adminMatch.Id);
    }

    [Fact]
    public async Task BatchUpdateDeskPositions_UpdatesMultipleDesksAndHandlesDuplicatesMissingAndEmptyUpdates()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        // 1. Empty batch returns 200 []
        var emptyRes = await adminClient.PatchAsJsonAsync(
            "/api/desks/positions",
            new BatchUpdateDeskPositionsRequest([]),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, emptyRes.StatusCode);
        var emptyUpdated = await emptyRes.Content.ReadFromJsonAsync<List<Desk>>(JsonOptions);
        Assert.NotNull(emptyUpdated);
        Assert.Empty(emptyUpdated);

        // 2. Multi-desk update with duplicate ID (last-write-wins) and missing ID
        var batchReq = new BatchUpdateDeskPositionsRequest(
        [
            new DeskPositionUpdateItem("desk-ldn-401", new DeskPosition(11, 21), Rotation: 90),
            new DeskPositionUpdateItem("desk-ldn-402", new DeskPosition(33, 44), Rotation: 180),
            new DeskPositionUpdateItem("desk-ldn-401", new DeskPosition(15, 25), Rotation: 270),
            new DeskPositionUpdateItem("desk-does-not-exist", new DeskPosition(99, 99), Rotation: 0)
        ]);

        var batchRes = await adminClient.PatchAsJsonAsync("/api/desks/positions", batchReq, JsonOptions);
        Assert.Equal(HttpStatusCode.OK, batchRes.StatusCode);

        var updatedList = await batchRes.Content.ReadFromJsonAsync<List<Desk>>(JsonOptions);
        Assert.NotNull(updatedList);
        Assert.Equal(2, updatedList.Count);

        var d401 = await adminClient.GetFromJsonAsync<Desk>("/api/desks/desk-ldn-401", JsonOptions);
        Assert.NotNull(d401);
        Assert.Equal(new DeskPosition(15, 25), d401.Position);
        Assert.Equal(270, d401.Rotation);

        var d402 = await adminClient.GetFromJsonAsync<Desk>("/api/desks/desk-ldn-402", JsonOptions);
        Assert.NotNull(d402);
        Assert.Equal(new DeskPosition(33, 44), d402.Position);
        Assert.Equal(180, d402.Rotation);
    }

    [Fact]
    public async Task GetDesksAvailability_BatchEndpoint_ComputesAvailabilityAcrossLocationAndFloor()
    {
        await using var factory = new TestWebApplicationFactory();
        using var marcusClient = factory.CreateAuthenticatedClient(
            email: "marcus.vance@acme-corp.internal",
            role: "employee");

        var map = await marcusClient.GetFromJsonAsync<Dictionary<string, SlotAvailability>>(
            "/api/desks/availability?locationId=loc-london&floorId=flr-ldn-4&date=2026-10-25",
            JsonOptions);

        Assert.NotNull(map);
        Assert.NotEmpty(map);

        // desk-ldn-404 is designated to Sarah and booked FullDay on 2026-10-25
        Assert.True(map.ContainsKey("desk-ldn-404"));
        Assert.False(map["desk-ldn-404"].FullDay);
        Assert.True(map["desk-ldn-404"].IsDesignatedToOther);
        Assert.Equal("Sarah Chen", map["desk-ldn-404"].DesignatedUser);

        // desk-ldn-420 requires approval and has Morning booked by Priya Patel
        Assert.True(map.ContainsKey("desk-ldn-420"));
        Assert.False(map["desk-ldn-420"].Morning);
        Assert.True(map["desk-ldn-420"].Afternoon);
        Assert.True(map["desk-ldn-420"].RequiresApproval);

        // desk-ldn-401 is completely available
        Assert.True(map.ContainsKey("desk-ldn-401"));
        Assert.True(map["desk-ldn-401"].FullDay);
    }

    [Fact]
    public async Task GetLocationOccupancyRange_ComputesDailyRatesExcludesCancelledRejectedAndValidatesRange()
    {
        await using var factory = new TestWebApplicationFactory();
        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var day1 = FutureUtcDate(10);
        var day2 = FutureUtcDate(11);
        var day3 = FutureUtcDate(12);

        // 1. Create and reject a request on day1
        var pendingRes = await employeeClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-420", day1, SlotType.FullDay, ApprovalReason: "Range test"),
            JsonOptions);
        var pendingBooking = (await pendingRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;
        await adminClient.PostAsJsonAsync(
            $"/api/bookings/{pendingBooking.Id}/reject",
            new RejectBookingRequest("Denied"),
            JsonOptions);

        // 2. Book confirmed on day2
        var confirmedRes = await employeeClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-401", day2, SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, confirmedRes.StatusCode);

        // 3. Query 3-day range day1 .. day3
        var range = await employeeClient.GetFromJsonAsync<Dictionary<string, LocationOccupancyResponse>>(
            $"/api/locations/loc-london/occupancy/range?startDate={day1}&endDate={day3}",
            JsonOptions);

        Assert.NotNull(range);
        Assert.Equal(3, range.Count);
        Assert.Equal(0, range[day1].Booked);
        Assert.Equal(1, range[day2].Booked);
        Assert.Equal(0, range[day3].Booked);
        Assert.True(range[day2].Total > 0);

        // 4. Invalid / inverted / excessive ranges return 400 BadRequest
        var badFormat = await employeeClient.GetAsync(
            "/api/locations/loc-london/occupancy/range?startDate=bad&endDate=2026-12-12");
        Assert.Equal(HttpStatusCode.BadRequest, badFormat.StatusCode);

        var inverted = await employeeClient.GetAsync(
            "/api/locations/loc-london/occupancy/range?startDate=2026-12-12&endDate=2026-12-10");
        Assert.Equal(HttpStatusCode.BadRequest, inverted.StatusCode);

        var tooWide = await employeeClient.GetAsync(
            "/api/locations/loc-london/occupancy/range?startDate=2026-01-01&endDate=2026-06-01");
        Assert.Equal(HttpStatusCode.BadRequest, tooWide.StatusCode);
    }

    [Fact]
    public async Task AuthEndpoints_TargetedUserResolution_WorksForKnownEmployeeAdminAndFallbackUser()
    {
        await using var factory = new TestWebApplicationFactory();
        using var sarahClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");
        using var brandNewClient = factory.CreateAuthenticatedClient(
            email: "brand.new@acme-corp.internal",
            role: "employee",
            uid: "uid-brand-new",
            displayName: "Brand New");

        var sarahMe = await sarahClient.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("usr-sarah", sarahMe.GetProperty("profile").GetProperty("id").GetString());
        Assert.Equal("employee", sarahMe.GetProperty("role").GetString());

        var sarahAdminCheck = await sarahClient.GetAsync("/api/auth/admin-check");
        Assert.Equal(HttpStatusCode.Forbidden, sarahAdminCheck.StatusCode);

        var adminCheck = await adminClient.GetAsync("/api/auth/admin-check");
        Assert.Equal(HttpStatusCode.OK, adminCheck.StatusCode);
        var adminPayload = await adminCheck.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(adminPayload.GetProperty("authorized").GetBoolean());
        Assert.Equal("admin", adminPayload.GetProperty("role").GetString());

        var newMe = await brandNewClient.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("usr-uid-brand-new", newMe.GetProperty("profile").GetProperty("id").GetString());
        Assert.Equal("Brand New", newMe.GetProperty("displayName").GetString());
    }

    [Fact]
    public async Task CreateUser_RejectsNonAdminEmployee_AndPreventsAdminEmailOverwrite()
    {
        await using var factory = new TestWebApplicationFactory();
        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        var attackWithoutRole = new CreateUserRequest(
            Id: "usr-admin-elena",
            Name: "Attacker",
            Email: "attacker@acme-corp.internal",
            Role: null);
        var responseWithoutRole = await employeeClient.PostAsJsonAsync("/api/users", attackWithoutRole, JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, responseWithoutRole.StatusCode);

        var attackWithEmployeeRole = new CreateUserRequest(
            Id: "usr-admin-elena",
            Name: "Attacker",
            Email: "attacker@acme-corp.internal",
            Role: Role.Employee);
        var responseWithEmployeeRole = await employeeClient.PostAsJsonAsync("/api/users", attackWithEmployeeRole, JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, responseWithEmployeeRole.StatusCode);

        var elenaForEmployee = await employeeClient.GetFromJsonAsync<UserDirectoryItemDto>("/api/users/usr-admin-elena", JsonOptions);
        Assert.NotNull(elenaForEmployee);
        Assert.Null(elenaForEmployee.Email);
        Assert.Equal(Role.Admin, elenaForEmployee.Role);

        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");
        var elena = await adminClient.GetFromJsonAsync<User>("/api/users/usr-admin-elena", JsonOptions);
        Assert.NotNull(elena);
        Assert.Equal("elena.rostova@acme-corp.internal", elena.Email);
        Assert.Equal(Role.Admin, elena.Role);
    }

    [Fact]
    public async Task AdminOnlyPolicy_AllowsDatabaseAdminWithoutAdminJwtClaim()
    {
        await using var factory = new TestWebApplicationFactory();
        using var bootstrapAdminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var createDbAdmin = new CreateUserRequest(
            Id: "usr-db-admin",
            Name: "Database Admin",
            Email: "db.admin@acme-corp.internal",
            Role: Role.Admin,
            Department: "Security",
            JobTitle: "Workplace Admin");

        var createRes = await bootstrapAdminClient.PostAsJsonAsync("/api/users", createDbAdmin, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        using var dbAdminClientWithoutJwtClaim = factory.CreateAuthenticatedClient(
            email: "db.admin@acme-corp.internal",
            role: "employee",
            uid: "uid-db-admin");

        var adminCheckRes = await dbAdminClientWithoutJwtClaim.GetAsync("/api/auth/admin-check");
        Assert.Equal(HttpStatusCode.OK, adminCheckRes.StatusCode);
        var adminCheckPayload = await adminCheckRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(adminCheckPayload.GetProperty("authorized").GetBoolean());
        Assert.Equal("admin", adminCheckPayload.GetProperty("role").GetString());

        var secondAdminReq = new CreateUserRequest(
            Id: "usr-db-admin-2",
            Name: "Second Admin",
            Email: "second.admin@acme-corp.internal",
            Role: Role.Admin);
        var secondAdminRes = await dbAdminClientWithoutJwtClaim.PostAsJsonAsync("/api/users", secondAdminReq, JsonOptions);
        Assert.Equal(HttpStatusCode.Created, secondAdminRes.StatusCode);

        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        var employeeAdminCheck = await employeeClient.GetAsync("/api/auth/admin-check");
        Assert.Equal(HttpStatusCode.Forbidden, employeeAdminCheck.StatusCode);

        var employeeCreateUser = await employeeClient.PostAsJsonAsync("/api/users", secondAdminReq, JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, employeeCreateUser.StatusCode);
    }

    [Fact]
    public async Task CreateBooking_ValidatesDateFormatPastDatesAndAdvanceBookingDaysLimit()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        var invalidDateRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-401", "not-a-date", SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidDateRes.StatusCode);
        var invalidPayload = await invalidDateRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions);
        Assert.False(invalidPayload?.Success ?? true);

        var pastDateRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-401", "2020-01-01", SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, pastDateRes.StatusCode);

        // London hub has AdvanceBookingDaysLimit = 30
        var beyondLondonLimitRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-401", FutureUtcDate(31), SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, beyondLondonLimitRes.StatusCode);

        // Belfast hub has AdvanceBookingDaysLimit = 21
        var beyondBelfastLimitRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-bfs-201", FutureUtcDate(22), SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, beyondBelfastLimitRes.StatusCode);

        // Booking exactly on AdvanceBookingDaysLimit boundary succeeds
        var boundaryRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-401", FutureUtcDate(30), SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, boundaryRes.StatusCode);
    }

    [Fact]
    public async Task UpdateBooking_RejectsSlotChangeWhenUserHasOverlappingBookingOnAnotherDesk()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        var testDate = FutureUtcDate(8);

        var morningRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-401", testDate, SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, morningRes.StatusCode);
        var morningBooking = (await morningRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;

        var afternoonRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-402", testDate, SlotType.Afternoon),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, afternoonRes.StatusCode);

        // Upgrading desk-ldn-401 Morning -> FullDay overlaps caller's Afternoon booking on desk-ldn-402
        var updateRes = await client.PutAsJsonAsync(
            $"/api/bookings/{morningBooking.Id}",
            new UpdateBookingRequest(Slot: SlotType.FullDay),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Conflict, updateRes.StatusCode);
    }

    [Fact]
    public async Task QueryFilters_SupportSnakeCaseAndPascalCaseEnumsAndRejectInvalidValues()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        var bookingsSnake = await client.GetFromJsonAsync<List<Booking>>(
            "/api/bookings?locationId=loc-london&startDate=2026-10-25&endDate=2026-10-28&status=pending_approval&slot=full_day",
            JsonOptions);
        Assert.NotNull(bookingsSnake);
        Assert.Contains(bookingsSnake, b => b.Id == "bkg-pending-1");

        var desksSnake = await client.GetFromJsonAsync<List<Desk>>(
            "/api/desks?locationId=loc-london&deskType=window_view&allocationType=requires_approval&status=active",
            JsonOptions);
        Assert.NotNull(desksSnake);
        Assert.NotEmpty(desksSnake);
        Assert.All(desksSnake, d =>
        {
            Assert.Equal(DeskType.WindowView, d.DeskType);
            Assert.Equal(DeskAllocationType.RequiresApproval, d.AllocationType);
            Assert.Equal(DeskStatus.Active, d.Status);
        });

        var dualScreenDesks = await client.GetFromJsonAsync<List<Desk>>(
            "/api/desks?locationId=loc-london&deskType=dual_screen",
            JsonOptions);
        Assert.NotNull(dualScreenDesks);
        Assert.NotEmpty(dualScreenDesks);
        Assert.All(dualScreenDesks, d => Assert.Equal(DeskType.DualScreen, d.DeskType));

        var usersSnake = await client.GetFromJsonAsync<List<UserDirectoryItemDto>>(
            "/api/users?role=admin",
            JsonOptions);
        Assert.NotNull(usersSnake);
        Assert.Contains(usersSnake, u => u.Id == "usr-admin-elena" && u.Email is null);

        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/bookings?status=not_valid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/desks?deskType=not_valid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/users?role=not_valid")).StatusCode);
    }

    [Fact]
    public async Task UpdateUserDeskAndLocation_SynchronizeDenormalizedDisplayFields()
    {
        await using var factory = new TestWebApplicationFactory();
        using var sarahClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var bookingDate = FutureUtcDate(9);
        var createRes = await sarahClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest("desk-ldn-404", bookingDate, SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var createdBooking = (await createRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions))!.Booking!;

        // 1. Update Sarah's Name and Department via PUT /api/users/me
        var userUpdateRes = await sarahClient.PutAsJsonAsync(
            "/api/users/me",
            new UpsertUserRequest(
                Name: "Sarah Chen-Renamed",
                Email: "sarah.chen@acme-corp.internal",
                Department: "Core Infrastructure"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, userUpdateRes.StatusCode);

        // 2. Rename Desk desk-ldn-404 via PUT /api/desks/{id}
        var existingDesk = await adminClient.GetFromJsonAsync<Desk>("/api/desks/desk-ldn-404", JsonOptions);
        Assert.NotNull(existingDesk);
        var deskUpdateRes = await adminClient.PutAsJsonAsync(
            "/api/desks/desk-ldn-404",
            existingDesk with { Code = "LDN-404-NEW", Name = "Renamed Engineering Seat" },
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, deskUpdateRes.StatusCode);

        // 3. Rename Location loc-london and Floor flr-ldn-4 via PUT /api/locations/{id}
        var existingLoc = await adminClient.GetFromJsonAsync<Location>("/api/locations/loc-london", JsonOptions);
        Assert.NotNull(existingLoc);
        var renamedFloors = existingLoc.Floors
            .Select(f => f.Id == "flr-ldn-4" ? f with { Name = "Floor 4 Renamed" } : f)
            .ToList();
        var locUpdateRes = await adminClient.PutAsJsonAsync(
            "/api/locations/loc-london",
            existingLoc with { Name = "London HQ Renamed", Floors = renamedFloors },
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, locUpdateRes.StatusCode);

        // Verify denormalized fields propagated to Booking and Desk
        var syncedBooking = await sarahClient.GetFromJsonAsync<Booking>($"/api/bookings/{createdBooking.Id}", JsonOptions);
        Assert.NotNull(syncedBooking);
        Assert.Equal("Sarah Chen-Renamed", syncedBooking.UserName);
        Assert.Equal("Core Infrastructure", syncedBooking.UserDepartment);
        Assert.Equal("LDN-404-NEW", syncedBooking.DeskCode);
        Assert.Equal("Renamed Engineering Seat", syncedBooking.DeskName);
        Assert.Equal("London HQ Renamed", syncedBooking.LocationName);
        Assert.Equal("Floor 4 Renamed", syncedBooking.FloorName);

        var syncedDesk = await sarahClient.GetFromJsonAsync<Desk>("/api/desks/desk-ldn-404", JsonOptions);
        Assert.NotNull(syncedDesk);
        Assert.Equal("Sarah Chen-Renamed", syncedDesk.DesignatedUserName);
    }

    [Fact]
    public async Task DeskPositionEndpoints_ValidateCoordinatesAndRotationBounds()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var invalidCreateCoords = await adminClient.PostAsJsonAsync(
            "/api/desks",
            new CreateDeskRequest(
                Code: "BAD-1",
                Name: "Invalid Coord Desk",
                LocationId: "loc-london",
                FloorId: "flr-ldn-4",
                ZoneId: "zn-ldn-4-eng",
                DeskType: DeskType.Standard,
                AllocationType: DeskAllocationType.Unreserved,
                DesignatedUserId: null,
                DesignatedUserName: null,
                DesignatedDepartment: null,
                RequiresApproval: null,
                Equipment: null,
                Status: DeskStatus.Active,
                Position: new DeskPosition(105, 50),
                Rotation: 0),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidCreateCoords.StatusCode);

        var invalidCreateRotation = await adminClient.PostAsJsonAsync(
            "/api/desks",
            new CreateDeskRequest(
                Code: "BAD-2",
                Name: "Invalid Rotation Desk",
                LocationId: "loc-london",
                FloorId: "flr-ldn-4",
                ZoneId: "zn-ldn-4-eng",
                DeskType: DeskType.Standard,
                AllocationType: DeskAllocationType.Unreserved,
                DesignatedUserId: null,
                DesignatedUserName: null,
                DesignatedDepartment: null,
                RequiresApproval: null,
                Equipment: null,
                Status: DeskStatus.Active,
                Position: new DeskPosition(50, 50),
                Rotation: 45),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, invalidCreateRotation.StatusCode);

        var badPatchCoord = await adminClient.PatchAsJsonAsync(
            "/api/desks/desk-ldn-401/position",
            new UpdateDeskPositionRequest(new DeskPosition(-1, 50), 90),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, badPatchCoord.StatusCode);

        var badPatchRotation = await adminClient.PatchAsJsonAsync(
            "/api/desks/desk-ldn-401/position",
            new UpdateDeskPositionRequest(new DeskPosition(50, 50), 360),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, badPatchRotation.StatusCode);

        var badBatch = await adminClient.PatchAsJsonAsync(
            "/api/desks/positions",
            new BatchUpdateDeskPositionsRequest([
                new DeskPositionUpdateItem("desk-ldn-401", new DeskPosition(20, 20), 90),
                new DeskPositionUpdateItem("desk-ldn-402", new DeskPosition(101, 20), 90)
            ]),
            JsonOptions);
        Assert.Equal(HttpStatusCode.BadRequest, badBatch.StatusCode);
    }

    [Fact]
    public async Task ForwardedHeaders_InProduction_IgnoresUntrustedProxyAndTrustsConfiguredProxy()
    {
        await using var baseFactory = new TestWebApplicationFactory();
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Production");
            builder.UseSetting("ForwardedHeaders:KnownProxies", "10.0.0.10");
            builder.UseSetting("ForwardedHeaders:KnownIPNetworks", "10.10.0.0/16");
        });

        var untrustedContext = await factory.Server.SendAsync(ctx =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("198.51.100.5");
            ctx.Request.Method = "GET";
            ctx.Request.Path = "/api/health";
            ctx.Request.Scheme = "http";
            ctx.Request.Headers["X-Forwarded-Proto"] = "https";
            ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.10";
        });

        Assert.Equal(200, untrustedContext.Response.StatusCode);
        Assert.Equal("http", untrustedContext.Request.Scheme);
        Assert.Equal(IPAddress.Parse("198.51.100.5"), untrustedContext.Connection.RemoteIpAddress);

        var trustedProxyContext = await factory.Server.SendAsync(ctx =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("10.0.0.10");
            ctx.Request.Method = "GET";
            ctx.Request.Path = "/api/health";
            ctx.Request.Scheme = "http";
            ctx.Request.Headers["X-Forwarded-Proto"] = "https";
            ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.10";
        });

        Assert.Equal(200, trustedProxyContext.Response.StatusCode);
        Assert.Equal("https", trustedProxyContext.Request.Scheme);
        Assert.Equal(IPAddress.Parse("203.0.113.10"), trustedProxyContext.Connection.RemoteIpAddress);

        var trustedNetworkContext = await factory.Server.SendAsync(ctx =>
        {
            ctx.Connection.RemoteIpAddress = IPAddress.Parse("10.10.1.25");
            ctx.Request.Method = "GET";
            ctx.Request.Path = "/api/health";
            ctx.Request.Scheme = "http";
            ctx.Request.Headers["X-Forwarded-Proto"] = "https";
            ctx.Request.Headers["X-Forwarded-For"] = "203.0.113.42";
        });

        Assert.Equal(200, trustedNetworkContext.Response.StatusCode);
        Assert.Equal("https", trustedNetworkContext.Request.Scheme);
        Assert.Equal(IPAddress.Parse("203.0.113.42"), trustedNetworkContext.Connection.RemoteIpAddress);
    }

    [Fact]
    public async Task RateLimiting_EnforcesLimitsOnBookingMutationsAndSearchRoutes()
    {
        await using var baseFactory = new TestWebApplicationFactory();
        await using var factory = baseFactory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("RateLimiting:SearchQueries:PermitLimit", "2");
            builder.UseSetting("RateLimiting:SearchQueries:WindowSeconds", "60");
            builder.UseSetting("RateLimiting:BookingMutations:PermitLimit", "2");
            builder.UseSetting("RateLimiting:BookingMutations:WindowSeconds", "60");
        });

        using var sarahClient = TestWebApplicationFactory.CreateAuthenticatedClient(
            factory,
            email: "sarah.chen@acme-corp.internal",
            role: "employee",
            uid: "uid-rate-sarah");

        // 1. Search queries rate limit (limit = 2)
        Assert.Equal(HttpStatusCode.OK, (await sarahClient.GetAsync("/api/desks?search=Focus")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await sarahClient.GetAsync("/api/desks?search=Focus")).StatusCode);

        var throttledSearch = await sarahClient.GetAsync("/api/desks?search=Focus");
        Assert.Equal(HttpStatusCode.TooManyRequests, throttledSearch.StatusCode);
        Assert.True(throttledSearch.Headers.Contains("Retry-After"));
        var searchBody = await throttledSearch.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("Too many requests", searchBody.GetProperty("message").GetString(), StringComparison.OrdinalIgnoreCase);

        // 2. Booking mutations rate limit (limit = 2, separate bucket from search)
        var firstBooking = await sarahClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-401",
                Date: FutureUtcDate(7),
                Slot: SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, firstBooking.StatusCode);

        var secondBooking = await sarahClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-402",
                Date: FutureUtcDate(8),
                Slot: SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, secondBooking.StatusCode);

        var throttledMutation = await sarahClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-403",
                Date: FutureUtcDate(9),
                Slot: SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.TooManyRequests, throttledMutation.StatusCode);
        Assert.True(throttledMutation.Headers.Contains("Retry-After"));
    }

    [Fact]
    public async Task UserEmailAndUidLookups_NormalizeCaseAndResolveViaIndexedEquality()
    {
        await using var factory = new TestWebApplicationFactory();

        // Mixed-case email claim resolves canonical seeded Sarah record and keeps email lowercase
        using var sarahUpperClient = factory.CreateAuthenticatedClient(
            email: "SARAH.CHEN@ACME-CORP.INTERNAL",
            role: "employee",
            uid: "Uid-Mixed-Case-99");

        var sarahUpsert = await sarahUpperClient.PutAsJsonAsync(
            "/api/users/me",
            new UpsertUserRequest(
                Name: "Sarah Chen",
                Email: "SARAH.CHEN@ACME-CORP.INTERNAL",
                Department: "Frontend Engineering"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, sarahUpsert.StatusCode);
        var sarahProfile = await sarahUpsert.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(sarahProfile);
        Assert.Equal("usr-sarah", sarahProfile.Id);
        Assert.Equal("sarah.chen@acme-corp.internal", sarahProfile.Email);

        // Admin creating a user with uppercase email persists normalized lowercase email
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        var createUserRes = await adminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                Id: null,
                Name: "Nora Patel",
                Email: "  NORA.PATEL@ACME-CORP.INTERNAL  ",
                Role: Role.Employee,
                Department: "Data Platform"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createUserRes.StatusCode);
        var createdUser = await createUserRes.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(createdUser);
        Assert.Equal("nora.patel@acme-corp.internal", createdUser.Email);
    }

    [Fact]
    public async Task GetBookings_SupportsLimitAndOffsetPagination_AndRejectsInvalidPagination()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        var badLimit = await client.GetAsync("/api/bookings?limit=0");
        Assert.Equal(HttpStatusCode.BadRequest, badLimit.StatusCode);

        var badOffset = await client.GetAsync("/api/bookings?offset=-1");
        Assert.Equal(HttpStatusCode.BadRequest, badOffset.StatusCode);

        var firstPage = await client.GetFromJsonAsync<List<Booking>>("/api/bookings?limit=2&offset=0", JsonOptions);
        var secondPage = await client.GetFromJsonAsync<List<Booking>>("/api/bookings?limit=2&offset=2", JsonOptions);
        Assert.NotNull(firstPage);
        Assert.NotNull(secondPage);
        Assert.Equal(2, firstPage.Count);
        Assert.True(secondPage.Count > 0);
        Assert.DoesNotContain(secondPage, b => firstPage.Any(fp => fp.Id == b.Id));
        Assert.True(string.CompareOrdinal(firstPage[0].Date, firstPage[1].Date) >= 0);
    }

    [Fact]
    public async Task GetWorkspaceAnalytics_ConsolidatesAvailabilityOccupancyColleaguesAndUserStats()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee",
            uid: "uid-sarah-analytics");

        var targetDate = FutureUtcDate(6);
        var todayIso = BookingDomainRules.GetTodayUtcDateString();

        // Create a morning booking on desk-ldn-401 for targetDate
        var bookingRes = await client.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-401",
                Date: targetDate,
                Slot: SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, bookingRes.StatusCode);

        var directFloorAvailability = await client.GetFromJsonAsync<Dictionary<string, SlotAvailability>>(
            $"/api/desks/availability?locationId=loc-london&floorId=flr-ldn-4&date={targetDate}",
            JsonOptions);
        Assert.NotNull(directFloorAvailability);
        Assert.True(directFloorAvailability.ContainsKey("desk-ldn-401"));
        Assert.False(directFloorAvailability["desk-ldn-401"].Morning);
        Assert.True(directFloorAvailability["desk-ldn-401"].Afternoon);

        var analytics = await client.GetFromJsonAsync<WorkspaceAnalyticsResponse>(
            $"/api/workspace/analytics?locationId=loc-london&selectedDate={targetDate}&todayDate={todayIso}&advanceDays=14&userId=usr-sarah",
            JsonOptions);

        Assert.NotNull(analytics);
        Assert.True(analytics.AvailabilityByDate.ContainsKey(todayIso));
        Assert.True(analytics.AvailabilityByDate.ContainsKey(targetDate));
        Assert.False(analytics.AvailabilityByDate[targetDate]["desk-ldn-401"].Morning);
        Assert.True(analytics.AvailabilityByDate[targetDate]["desk-ldn-401"].Afternoon);

        Assert.Equal(14, analytics.OccupancyByDate.Count);
        Assert.True(analytics.OccupancyByDate[targetDate].Booked >= 1);

        Assert.True(analytics.ColleaguesByDate.ContainsKey(targetDate));
        Assert.Contains(analytics.ColleaguesByDate[targetDate], b => b.DeskId == "desk-ldn-401" && b.UserId == "usr-sarah");

        Assert.NotNull(analytics.UserStats);
        Assert.True(analytics.UserStats.TotalBookings >= 1);
    }

    [Fact]
    public async Task BootstrapOwner_IsSeededByDefault_ReconciledOnPopulatedDatabase_AndRetainedAcrossReset()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        // 1. Default seeded users include srafferty89@gmail.com with wire role "owner"
        var usersJson = await adminClient.GetFromJsonAsync<JsonElement>("/api/users");
        var usersArray = usersJson.EnumerateArray().ToList();
        var ownerEntry = usersArray.SingleOrDefault(u =>
            string.Equals(u.GetProperty("email").GetString(), BootstrapOwnerOptions.DefaultEmail, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(JsonValueKind.Object, ownerEntry.ValueKind);
        Assert.Equal("owner", ownerEntry.GetProperty("role").GetString());
        Assert.Equal(BootstrapOwnerOptions.DefaultId, ownerEntry.GetProperty("id").GetString());

        // 2. Simulate an already-populated DB where srafferty89@gmail.com was downgraded to Employee
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            var existingOwner = await db.Users.AsNoTracking().SingleAsync(u => u.Email == BootstrapOwnerOptions.DefaultEmail);
            db.Users.Update(existingOwner with { Role = Role.Employee });
            await db.SaveChangesAsync();
        }

        // Re-running EnsureSeededAsync on a non-empty database upgrades srafferty89@gmail.com back to Owner
        await DeskinationSeeder.EnsureSeededAsync(factory.Services);

        using (var verifyScope = factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            var reconciled = await db.Users.AsNoTracking().SingleAsync(u => u.Email == BootstrapOwnerOptions.DefaultEmail);
            Assert.Equal(Role.Owner, reconciled.Role);
        }

        // 3. Simulate an already-populated DB where the owner record was removed completely
        using (var deleteScope = factory.Services.CreateScope())
        {
            var db = deleteScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            await db.Users.Where(u => u.Email == BootstrapOwnerOptions.DefaultEmail).ExecuteDeleteAsync();
            Assert.True(await db.Users.AnyAsync());
        }

        await DeskinationSeeder.EnsureSeededAsync(factory.Services);

        using (var verifyInsertedScope = factory.Services.CreateScope())
        {
            var db = verifyInsertedScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            var reseeded = await db.Users.AsNoTracking().SingleAsync(u => u.Email == BootstrapOwnerOptions.DefaultEmail);
            Assert.Equal(Role.Owner, reseeded.Role);
        }

        // 4. Workspace reset retains srafferty89@gmail.com as Owner
        var resetRes = await adminClient.PostAsync("/api/workspace/reset", null);
        Assert.Equal(HttpStatusCode.OK, resetRes.StatusCode);

        var snapshot = await resetRes.Content.ReadFromJsonAsync<WorkspaceSnapshotResponse>(JsonOptions);
        Assert.NotNull(snapshot);
        var resetOwner = Assert.Single(snapshot.Users, u =>
            string.Equals(u.Email, BootstrapOwnerOptions.DefaultEmail, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(Role.Owner, resetOwner.Role);
    }

    [Fact]
    public async Task OwnerAuthorizationAndNonDemotion_EnforcesOwnerHierarchy()
    {
        await using var factory = new TestWebApplicationFactory();

        // Owner signs in with a standard Firebase employee claim; backend reconciles srafferty89@gmail.com as Owner
        using var seanClient = factory.CreateAuthenticatedClient(
            email: "SRAFFERTY89@GMAIL.COM",
            role: "employee",
            uid: "firebase-sean-owner");

        using var elenaAdminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        // 1. Owner passes EmployeeOrAdmin, AdminOnly, and OwnerOnly
        Assert.Equal(HttpStatusCode.OK, (await seanClient.GetAsync("/api/auth/admin-check")).StatusCode);
        var ownerCheckRes = await seanClient.GetAsync("/api/auth/owner-check");
        Assert.Equal(HttpStatusCode.OK, ownerCheckRes.StatusCode);
        var ownerCheckPayload = await ownerCheckRes.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("owner", ownerCheckPayload.GetProperty("role").GetString());

        // Regular Admin passes AdminOnly but receives 403 Forbidden on OwnerOnly
        Assert.Equal(HttpStatusCode.OK, (await elenaAdminClient.GetAsync("/api/auth/admin-check")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await elenaAdminClient.GetAsync("/api/auth/owner-check")).StatusCode);

        // 2. PUT /api/users/me cannot demote srafferty89@gmail.com even with Role=Employee in payload
        var selfSyncRes = await seanClient.PutAsJsonAsync(
            "/api/users/me",
            new UpsertUserRequest(
                Name: "Sean Rafferty",
                Email: "srafferty89@gmail.com",
                Department: "Platform & Executive Leadership",
                JobTitle: "Platform Owner",
                Role: Role.Employee),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, selfSyncRes.StatusCode);
        var syncedOwner = await selfSyncRes.Content.ReadFromJsonAsync<User>(JsonOptions);
        Assert.NotNull(syncedOwner);
        Assert.Equal(Role.Owner, syncedOwner.Role);
        Assert.Equal("srafferty89@gmail.com", syncedOwner.Email);

        // 3. Regular Admin cannot create or modify Owner accounts via POST /api/users
        var createOwnerByAdmin = await elenaAdminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                Id: null,
                Name: "Attempted Owner",
                Email: "spoof.owner@acme-corp.internal",
                Role: Role.Owner),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, createOwnerByAdmin.StatusCode);

        var modifyBootstrapOwnerByAdmin = await elenaAdminClient.PostAsJsonAsync(
            "/api/users",
            new CreateUserRequest(
                Id: BootstrapOwnerOptions.DefaultId,
                Name: "Downgrade Sean",
                Email: "srafferty89@gmail.com",
                Role: Role.Employee),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Forbidden, modifyBootstrapOwnerByAdmin.StatusCode);

        // 4. Owner has full admin booking privileges (bypasses requires_approval)
        var ownerBookingRes = await seanClient.PostAsJsonAsync(
            "/api/bookings",
            new CreateBookingRequest(
                DeskId: "desk-ldn-420",
                Date: FutureUtcDate(11),
                Slot: SlotType.Morning),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, ownerBookingRes.StatusCode);
        var action = await ownerBookingRes.Content.ReadFromJsonAsync<BookingActionResponse>(JsonOptions);
        Assert.NotNull(action?.Booking);
        Assert.Equal(BookingStatus.Confirmed, action.Booking.Status);
    }

    [Fact]
    public async Task BootstrapTestAccounts_AreSeededReconciledAndEnforcedWithExpectedRoles()
    {
        await using var factory = new TestWebApplicationFactory();

        // 1. Verify seeding creates all 4 test accounts with their expected roles
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            var testUser = await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testuser@email.com");
            var testManager = await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testmanager@email.com");
            var testAdmin = await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testadmin@email.com");
            var testOwner = await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testowner@email.com");

            Assert.Equal(Role.Employee, testUser.Role);
            Assert.Equal(Role.Manager, testManager.Role);
            Assert.Equal(Role.Admin, testAdmin.Role);
            Assert.Equal(Role.Owner, testOwner.Role);

            // Mutate roles in DB to verify reconciliation restores them
            db.Users.Update(testUser with { Role = Role.Admin });
            db.Users.Update(testManager with { Role = Role.Employee });
            db.Users.Update(testAdmin with { Role = Role.Employee });
            db.Users.Update(testOwner with { Role = Role.Employee });
            await db.SaveChangesAsync();
        }

        await DeskinationSeeder.EnsureSeededAsync(factory.Services);

        using (var verifyScope = factory.Services.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            Assert.Equal(Role.Employee, (await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testuser@email.com")).Role);
            Assert.Equal(Role.Manager, (await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testmanager@email.com")).Role);
            Assert.Equal(Role.Admin, (await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testadmin@email.com")).Role);
            Assert.Equal(Role.Owner, (await db.Users.AsNoTracking().SingleAsync(u => u.Email == "testowner@email.com")).Role);
        }

        // 2. Verify auth resolution & policy checks regardless of Firebase claim
        using var userClient = factory.CreateAuthenticatedClient(email: "testuser@email.com", role: "employee", uid: "fb-test-user");
        using var managerClient = factory.CreateAuthenticatedClient(email: "testmanager@email.com", role: "employee", uid: "fb-test-manager");
        using var adminClient = factory.CreateAuthenticatedClient(email: "testadmin@email.com", role: "employee", uid: "fb-test-admin");
        using var ownerClient = factory.CreateAuthenticatedClient(email: "TESTOWNER@EMAIL.COM", role: "employee", uid: "fb-test-owner");

        Assert.Equal(HttpStatusCode.Forbidden, (await userClient.GetAsync("/api/auth/admin-check")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await managerClient.GetAsync("/api/auth/admin-check")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/auth/admin-check")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await adminClient.GetAsync("/api/auth/owner-check")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.GetAsync("/api/auth/admin-check")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ownerClient.GetAsync("/api/auth/owner-check")).StatusCode);

        // 3. Verify GET /api/users/me returns the mapped role for each account
        var meUser = await userClient.GetFromJsonAsync<User>("/api/users/me", JsonOptions);
        var meManager = await managerClient.GetFromJsonAsync<User>("/api/users/me", JsonOptions);
        var meAdmin = await adminClient.GetFromJsonAsync<User>("/api/users/me", JsonOptions);
        var meOwner = await ownerClient.GetFromJsonAsync<User>("/api/users/me", JsonOptions);

        Assert.Equal(Role.Employee, meUser?.Role);
        Assert.Equal(Role.Manager, meManager?.Role);
        Assert.Equal(Role.Admin, meAdmin?.Role);
        Assert.Equal(Role.Owner, meOwner?.Role);
    }

    [Fact]
    public async Task BookingsEndpoint_EnforcesDefaultLimit_KeysetCursorPagination_AndExposesHeaders()
    {
        using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        // Seed enough bookings to exceed DefaultBookingsLimit (100) and verify strict deterministic ordering
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            var existingCount = await db.Bookings.CountAsync();
            var needed = 105 - existingCount;
            var seedDate = "2026-12-01";
            var seedCreatedAt = "2026-11-20T12:00:00.0000000Z";
            for (var i = 0; i < needed; i++)
            {
                db.Bookings.Add(new Booking(
                    Id: $"bkg-page-{i:D3}",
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
                    UserDepartment: "Platform Engineering",
                    Date: seedDate,
                    Slot: SlotType.Morning,
                    Status: BookingStatus.Cancelled,
                    CreatedAt: seedCreatedAt));
            }

            await db.SaveChangesAsync();
        }

        // 1. Omitting limit enforces DefaultBookingsLimit (100) and returns pagination headers
        var defaultRes = await client.GetAsync("/api/bookings");
        Assert.Equal(HttpStatusCode.OK, defaultRes.StatusCode);
        var defaultItems = await defaultRes.Content.ReadFromJsonAsync<List<Booking>>(JsonOptions);
        Assert.NotNull(defaultItems);
        Assert.Equal(100, defaultItems.Count);
        Assert.Equal("105", defaultRes.Headers.GetValues("X-Total-Count").Single());
        Assert.Equal("true", defaultRes.Headers.GetValues("X-Has-More").Single());
        var firstNextCursor = defaultRes.Headers.GetValues("X-Next-Cursor").Single();
        Assert.False(string.IsNullOrWhiteSpace(firstNextCursor));

        // 2. Follow cursor to get the remaining 5 items with zero duplicates
        var secondRes = await client.GetAsync($"/api/bookings?cursor={Uri.EscapeDataString(firstNextCursor)}");
        Assert.Equal(HttpStatusCode.OK, secondRes.StatusCode);
        var secondItems = await secondRes.Content.ReadFromJsonAsync<List<Booking>>(JsonOptions);
        Assert.NotNull(secondItems);
        Assert.Equal(5, secondItems.Count);
        Assert.Equal("105", secondRes.Headers.GetValues("X-Total-Count").Single());
        Assert.Equal("false", secondRes.Headers.GetValues("X-Has-More").Single());
        Assert.False(secondRes.Headers.Contains("X-Next-Cursor"));

        var combinedIds = defaultItems.Concat(secondItems).Select(b => b.Id).ToList();
        Assert.Equal(105, combinedIds.Count);
        Assert.Equal(105, combinedIds.Distinct(StringComparer.Ordinal).Count());

        // 3. Multi-page cursor walk with small limit verifies tie-breaker ordering on identical Date & CreatedAt
        var walkedIds = new List<string>();
        string? cursor = null;
        do
        {
            var url = cursor is null
                ? "/api/bookings?date=2026-12-01&limit=25"
                : $"/api/bookings?date=2026-12-01&limit=25&cursor={Uri.EscapeDataString(cursor)}";
            var pageRes = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, pageRes.StatusCode);
            var pageItems = await pageRes.Content.ReadFromJsonAsync<List<Booking>>(JsonOptions);
            Assert.NotNull(pageItems);
            walkedIds.AddRange(pageItems.Select(b => b.Id));

            var hasMore = pageRes.Headers.GetValues("X-Has-More").Single() == "true";
            cursor = hasMore ? pageRes.Headers.GetValues("X-Next-Cursor").Single() : null;
        }
        while (cursor is not null);

        Assert.Equal(walkedIds.Distinct(StringComparer.Ordinal).Count(), walkedIds.Count);
        Assert.Equal(walkedIds.OrderByDescending(id => id, StringComparer.Ordinal).ToList(), walkedIds);

        // 4. Reject invalid cursor, cursor+offset, limit<=0, and offset<0
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/bookings?cursor=not-valid-base64!!!")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync($"/api/bookings?cursor={Uri.EscapeDataString(firstNextCursor)}&offset=1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/bookings?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/bookings?offset=-1")).StatusCode);

        // 5. Clamps oversized limit to MaxPageSize (500)
        var clampedRes = await client.GetAsync("/api/bookings?limit=9999");
        Assert.Equal(HttpStatusCode.OK, clampedRes.StatusCode);
        Assert.Equal("105", clampedRes.Headers.GetValues("X-Total-Count").Single());
    }

    [Fact]
    public async Task UsersAndDesksEndpoints_SupportBoundedPaginationAndExposeCorsHeaders()
    {
        using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        // Users pagination
        var usersPage1Res = await client.GetAsync("/api/users?limit=2&offset=0");
        Assert.Equal(HttpStatusCode.OK, usersPage1Res.StatusCode);
        var usersPage1 = await usersPage1Res.Content.ReadFromJsonAsync<List<User>>(JsonOptions);
        Assert.NotNull(usersPage1);
        Assert.Equal(2, usersPage1.Count);
        var totalUsers = int.Parse(usersPage1Res.Headers.GetValues("X-Total-Count").Single());
        Assert.True(totalUsers > 2);
        Assert.Equal("true", usersPage1Res.Headers.GetValues("X-Has-More").Single());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/users?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/users?offset=-1")).StatusCode);

        // Desks pagination
        var desksPage1Res = await client.GetAsync("/api/desks?limit=3&offset=0");
        Assert.Equal(HttpStatusCode.OK, desksPage1Res.StatusCode);
        var desksPage1 = await desksPage1Res.Content.ReadFromJsonAsync<List<Desk>>(JsonOptions);
        Assert.NotNull(desksPage1);
        Assert.Equal(3, desksPage1.Count);
        var totalDesks = int.Parse(desksPage1Res.Headers.GetValues("X-Total-Count").Single());
        Assert.True(totalDesks > 3);
        Assert.Equal("true", desksPage1Res.Headers.GetValues("X-Has-More").Single());
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/desks?limit=0")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/desks?offset=-1")).StatusCode);

        // CORS exposes pagination headers to allowed UI origin
        using var corsReq = new HttpRequestMessage(HttpMethod.Get, "/api/bookings?limit=1");
        corsReq.Headers.Add("Origin", "http://localhost:3000");
        var corsRes = await client.SendAsync(corsReq);
        Assert.Equal(HttpStatusCode.OK, corsRes.StatusCode);
        var exposed = corsRes.Headers.GetValues("Access-Control-Expose-Headers").Single();
        Assert.Contains("X-Total-Count", exposed);
        Assert.Contains("X-Has-More", exposed);
        Assert.Contains("X-Next-Cursor", exposed);
    }

    [Fact]
    public async Task GetDesks_SearchMatchesAllFieldsInSql_AndRespectsPaginationHeaders()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        // Code (case-insensitive)
        var byCode = await client.GetFromJsonAsync<List<Desk>>("/api/desks?search=ldn-401", JsonOptions);
        Assert.NotNull(byCode);
        Assert.Contains(byCode, d => d.Id == "desk-ldn-401");

        // Name
        var byName = await client.GetFromJsonAsync<List<Desk>>("/api/desks?search=focus%20pod%20alpha", JsonOptions);
        Assert.NotNull(byName);
        Assert.Contains(byName, d => d.Id == "desk-ldn-401");

        // DesignatedUserName
        var byDesignatedUser = await client.GetFromJsonAsync<List<Desk>>("/api/desks?search=sarah%20chen", JsonOptions);
        Assert.NotNull(byDesignatedUser);
        Assert.NotEmpty(byDesignatedUser);
        Assert.All(byDesignatedUser, d => Assert.Contains("Sarah Chen", d.DesignatedUserName ?? string.Empty, StringComparison.OrdinalIgnoreCase));

        // DesignatedDepartment
        var byDesignatedDept = await client.GetFromJsonAsync<List<Desk>>("/api/desks?search=executive%20%26%20legal", JsonOptions);
        Assert.NotNull(byDesignatedDept);
        Assert.NotEmpty(byDesignatedDept);
        Assert.All(byDesignatedDept, d => Assert.Contains("Executive & Legal", d.DesignatedDepartment ?? string.Empty, StringComparison.OrdinalIgnoreCase));

        // Equipment with quotes and pagination
        var equipPageRes = await client.GetAsync("/api/desks?search=27%22&limit=1&offset=0");
        Assert.Equal(HttpStatusCode.OK, equipPageRes.StatusCode);
        var equipPage = await equipPageRes.Content.ReadFromJsonAsync<List<Desk>>(JsonOptions);
        Assert.NotNull(equipPage);
        Assert.Single(equipPage);
        var equipTotal = int.Parse(equipPageRes.Headers.GetValues("X-Total-Count").Single());
        Assert.True(equipTotal > 1);
        Assert.Equal("true", equipPageRes.Headers.GetValues("X-Has-More").Single());

        // Unmatched search returns empty list with zero total
        var unmatchedRes = await client.GetAsync("/api/desks?search=nonexistent-desk-xyz-999");
        Assert.Equal(HttpStatusCode.OK, unmatchedRes.StatusCode);
        var unmatched = await unmatchedRes.Content.ReadFromJsonAsync<List<Desk>>(JsonOptions);
        Assert.NotNull(unmatched);
        Assert.Empty(unmatched);
        Assert.Equal("0", unmatchedRes.Headers.GetValues("X-Total-Count").Single());
        Assert.Equal("false", unmatchedRes.Headers.GetValues("X-Has-More").Single());
    }

    [Fact]
    public async Task GetUsers_DepartmentFilter_MatchesExactCaseInsensitiveOnly()
    {
        await using var factory = new TestWebApplicationFactory();
        using var client = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");

        // Exact case-insensitive match succeeds
        var exactMatches = await client.GetFromJsonAsync<List<User>>(
            "/api/users?department=workplace%20operations",
            JsonOptions);
        Assert.NotNull(exactMatches);
        var admin = Assert.Single(exactMatches);
        Assert.Equal("usr-admin-elena", admin.Id);

        // Partial substring must NOT match
        var partialMatches = await client.GetFromJsonAsync<List<User>>(
            "/api/users?department=Workplace",
            JsonOptions);
        Assert.NotNull(partialMatches);
        Assert.Empty(partialMatches);
    }

    [Fact]
    public async Task DeleteLocation_CascadesDeletionToDesksAndBookings_AndLeavesOtherLocationsIntact()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        using (var setupScope = factory.Services.CreateScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            var belfastDesk = await db.Desks.AsNoTracking().FirstAsync(d => d.LocationId == "loc-belfast");
            db.Bookings.Add(new Booking(
                Id: "bkg-belfast-keep",
                DeskId: belfastDesk.Id,
                DeskCode: belfastDesk.Code,
                DeskName: belfastDesk.Name,
                LocationId: "loc-belfast",
                LocationName: "Belfast Hub",
                FloorId: belfastDesk.FloorId,
                FloorName: "Floor 2",
                UserId: "usr-sarah",
                UserName: "Sarah Chen",
                UserEmail: "sarah.chen@acme-corp.internal",
                UserDepartment: "Frontend Engineering",
                Date: "2026-12-25",
                Slot: SlotType.FullDay,
                Status: BookingStatus.Confirmed,
                CreatedAt: "2026-12-22T00:00:00.000Z"));
            await db.SaveChangesAsync();
        }

        var londonDesksBefore = await adminClient.GetFromJsonAsync<List<Desk>>("/api/desks?locationId=loc-london", JsonOptions);
        var londonBookingsBefore = await adminClient.GetFromJsonAsync<List<Booking>>("/api/bookings?locationId=loc-london", JsonOptions);
        var belfastDesksBefore = await adminClient.GetFromJsonAsync<List<Desk>>("/api/desks?locationId=loc-belfast", JsonOptions);
        var belfastBookingsBefore = await adminClient.GetFromJsonAsync<List<Booking>>("/api/bookings?locationId=loc-belfast", JsonOptions);

        Assert.NotEmpty(londonDesksBefore!);
        Assert.NotEmpty(londonBookingsBefore!);
        Assert.NotEmpty(belfastDesksBefore!);
        Assert.NotEmpty(belfastBookingsBefore!);

        var deleteRes = await adminClient.DeleteAsync("/api/locations/loc-london");
        Assert.Equal(HttpStatusCode.NoContent, deleteRes.StatusCode);

        Assert.Equal(HttpStatusCode.NotFound, (await adminClient.GetAsync("/api/locations/loc-london")).StatusCode);
        Assert.Empty((await adminClient.GetFromJsonAsync<List<Desk>>("/api/desks?locationId=loc-london", JsonOptions))!);
        Assert.Empty((await adminClient.GetFromJsonAsync<List<Booking>>("/api/bookings?locationId=loc-london", JsonOptions))!);

        // Other locations, desks, and bookings remain intact
        Assert.Equal(HttpStatusCode.OK, (await adminClient.GetAsync("/api/locations/loc-belfast")).StatusCode);
        Assert.Equal(belfastDesksBefore!.Count, (await adminClient.GetFromJsonAsync<List<Desk>>("/api/desks?locationId=loc-belfast", JsonOptions))!.Count);
        Assert.Equal(belfastBookingsBefore!.Count, (await adminClient.GetFromJsonAsync<List<Booking>>("/api/bookings?locationId=loc-belfast", JsonOptions))!.Count);

        // Deleting a nonexistent location returns 404
        Assert.Equal(HttpStatusCode.NotFound, (await adminClient.DeleteAsync("/api/locations/loc-does-not-exist")).StatusCode);
    }

    [Fact]
    public async Task DeleteLocation_RollsBackTransaction_WhenLocationDeleteFails()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        int expectedDesks;
        int expectedBookings;
        using (var setupScope = factory.Services.CreateScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            expectedDesks = await db.Desks.CountAsync(d => d.LocationId == "loc-london");
            expectedBookings = await db.Bookings.CountAsync(b => b.LocationId == "loc-london");
            Assert.True(expectedDesks > 0);
            Assert.True(expectedBookings > 0);

            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TEMP TRIGGER fail_loc_delete
                BEFORE DELETE ON "Locations"
                BEGIN
                    SELECT RAISE(ABORT, 'simulated location delete failure');
                END;
                """);
        }

        try
        {
            var res = await adminClient.DeleteAsync("/api/locations/loc-london");
            Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        }
        finally
        {
            using var cleanupScope = factory.Services.CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS fail_loc_delete;");
        }

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
        Assert.True(await verifyDb.Locations.AnyAsync(l => l.Id == "loc-london"));
        Assert.Equal(expectedDesks, await verifyDb.Desks.CountAsync(d => d.LocationId == "loc-london"));
        Assert.Equal(expectedBookings, await verifyDb.Bookings.CountAsync(b => b.LocationId == "loc-london"));
    }

    [Fact]
    public async Task DeleteDesk_RollsBackTransaction_WhenDeskDeleteFails()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        int expectedBookings;
        using (var setupScope = factory.Services.CreateScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            expectedBookings = await db.Bookings.CountAsync(b => b.DeskId == "desk-ldn-404");
            Assert.True(expectedBookings > 0);

            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TEMP TRIGGER fail_desk_delete
                BEFORE DELETE ON "Desks"
                BEGIN
                    SELECT RAISE(ABORT, 'simulated desk delete failure');
                END;
                """);
        }

        try
        {
            var res = await adminClient.DeleteAsync("/api/desks/desk-ldn-404");
            Assert.Equal(HttpStatusCode.InternalServerError, res.StatusCode);
        }
        finally
        {
            using var cleanupScope = factory.Services.CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS fail_desk_delete;");
        }

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
        Assert.True(await verifyDb.Desks.AnyAsync(d => d.Id == "desk-ldn-404"));
        Assert.Equal(expectedBookings, await verifyDb.Bookings.CountAsync(b => b.DeskId == "desk-ldn-404"));
    }

    [Fact]
    public async Task ResetToDefaultsAsync_RollsBackTransaction_WhenReseedFails()
    {
        await using var factory = new TestWebApplicationFactory();
        await factory.EnsureSeededAsync();

        var customUserId = "usr-custom-rollback-test";
        var customDeskId = "desk-custom-rollback-test";
        var customBookingId = "bkg-custom-rollback-test";

        using (var setupScope = factory.Services.CreateScope())
        {
            var db = setupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Users.Add(new User(
                Id: customUserId,
                Name: "Rollback Tester",
                Email: "rollback.tester@acme-corp.internal",
                Role: Role.Employee,
                Department: "QA",
                JobTitle: "Engineer",
                AvatarColor: "bg-slate-600"));
            db.Desks.Add(new Desk(
                Id: customDeskId,
                Code: "RB-001",
                Name: "Rollback Desk",
                LocationId: "loc-london",
                FloorId: "flr-ldn-4",
                ZoneId: "zn-ldn-focus",
                DeskType: DeskType.Standard,
                AllocationType: DeskAllocationType.Unreserved,
                DesignatedUserId: null,
                DesignatedUserName: null,
                DesignatedDepartment: null,
                RequiresApproval: false,
                Equipment: ["Single Monitor"],
                Status: DeskStatus.Active,
                Position: new DeskPosition(10, 10)));
            db.Bookings.Add(new Booking(
                Id: customBookingId,
                DeskId: customDeskId,
                DeskCode: "RB-001",
                DeskName: "Rollback Desk",
                LocationId: "loc-london",
                LocationName: "London HQ",
                FloorId: "flr-ldn-4",
                FloorName: "Level 4",
                UserId: customUserId,
                UserName: "Rollback Tester",
                UserEmail: "rollback.tester@acme-corp.internal",
                UserDepartment: "QA",
                Date: "2026-12-25",
                Slot: SlotType.FullDay,
                Status: BookingStatus.Confirmed,
                CreatedAt: "2026-12-22T00:00:00.000Z"));
            await db.SaveChangesAsync();

            await db.Database.ExecuteSqlRawAsync(
                """
                CREATE TEMP TRIGGER fail_bookings_reseed
                BEFORE INSERT ON "Bookings"
                BEGIN
                    SELECT RAISE(ABORT, 'simulated reseed failure');
                END;
                """);
        }

        try
        {
            using var resetScope = factory.Services.CreateScope();
            var db = resetScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            await Assert.ThrowsAsync<DbUpdateException>(() => DeskinationSeeder.ResetToDefaultsAsync(db));
        }
        finally
        {
            using var cleanupScope = factory.Services.CreateScope();
            var db = cleanupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            await db.Database.ExecuteSqlRawAsync("DROP TRIGGER IF EXISTS fail_bookings_reseed;");
        }

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
        Assert.True(await verifyDb.Users.AnyAsync(u => u.Id == customUserId));
        Assert.True(await verifyDb.Desks.AnyAsync(d => d.Id == customDeskId));
        Assert.True(await verifyDb.Bookings.AnyAsync(b => b.Id == customBookingId));
        Assert.Equal(DeskinationSeeder.InitialLocations.Count, await verifyDb.Locations.CountAsync());
    }

    [Fact]
    public async Task GetDailyOccupancyReport_EnforcesAdminPolicyValidatesRangeAndAggregatesAcrossHistory()
    {
        await using var factory = new TestWebApplicationFactory();
        using var employeeClient = factory.CreateAuthenticatedClient(
            email: "sarah.chen@acme-corp.internal",
            role: "employee");
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        // 1. Seed a historical booking >90 days in the past (outside default client hydration window)
        var oldDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-120).ToString("yyyy-MM-dd");
        var nextDay = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-119).ToString("yyyy-MM-dd");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Bookings.AddRange(
                new Booking(
                    Id: "bkg-old-active-1",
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
                    UserDepartment: "Engineering",
                    Date: oldDate,
                    Slot: SlotType.Morning,
                    Status: BookingStatus.CheckedIn,
                    CreatedAt: $"{oldDate}T08:00:00.000Z"),
                new Booking(
                    Id: "bkg-old-cancel-1",
                    DeskId: "desk-ldn-402",
                    DeskCode: "LDN-402",
                    DeskName: "Desk 402",
                    LocationId: "loc-london",
                    LocationName: "London HQ",
                    FloorId: "flr-ldn-4",
                    FloorName: "Level 4",
                    UserId: "usr-admin-elena",
                    UserName: "Elena Rostova",
                    UserEmail: "elena.rostova@acme-corp.internal",
                    UserDepartment: "Workplace",
                    Date: oldDate,
                    Slot: SlotType.Afternoon,
                    Status: BookingStatus.Cancelled,
                    CreatedAt: $"{oldDate}T08:30:00.000Z"),
                new Booking(
                    Id: "bkg-old-bfs-1",
                    DeskId: "desk-bfs-201",
                    DeskCode: "BFS-201",
                    DeskName: "Desk 201",
                    LocationId: "loc-belfast",
                    LocationName: "Belfast Hub",
                    FloorId: "flr-bfs-2",
                    FloorName: "Level 2",
                    UserId: "usr-sarah",
                    UserName: "Sarah Chen",
                    UserEmail: "sarah.chen@acme-corp.internal",
                    UserDepartment: "Engineering",
                    Date: nextDay,
                    Slot: SlotType.FullDay,
                    Status: BookingStatus.Confirmed,
                    CreatedAt: $"{nextDay}T08:00:00.000Z"));
            await db.SaveChangesAsync();
        }

        // 2. Employee is forbidden (AdminOnly policy)
        var employeeRes = await employeeClient.GetAsync(
            $"/api/locations/occupancy/report?startDate={oldDate}&endDate={nextDay}&locationId=loc-london");
        Assert.Equal(HttpStatusCode.Forbidden, employeeRes.StatusCode);

        // 3. Single-location report captures historical booking & cancellation accurately
        var londonReport = await adminClient.GetFromJsonAsync<DailyOccupancyReportResponse>(
            $"/api/locations/occupancy/report?startDate={oldDate}&endDate={nextDay}&locationId=loc-london",
            JsonOptions);
        Assert.NotNull(londonReport);
        Assert.Equal(2, londonReport.Rows.Count);
        var day1 = londonReport.Rows.Single(r => r.Date == oldDate);
        Assert.Equal(1, day1.BookedDesksCount);
        Assert.Equal(1, day1.MorningCount);
        Assert.Equal(1, day1.CheckedInCount);
        Assert.Equal(1, day1.CancellationsCount);
        Assert.Equal("Sarah Chen", day1.AttendeeNames);
        Assert.Equal(1, londonReport.TotalBookings);
        Assert.Equal(1, londonReport.UniqueEmployees);
        Assert.Equal(1, londonReport.TotalCancellations);

        // 4. All-locations report aggregates across London & Belfast (deduplicating uniqueEmployees)
        var allReport = await adminClient.GetFromJsonAsync<DailyOccupancyReportResponse>(
            $"/api/locations/occupancy/report?startDate={oldDate}&endDate={nextDay}",
            JsonOptions);
        Assert.NotNull(allReport);
        Assert.Equal(2 * DeskinationSeeder.InitialLocations.Count, allReport.Rows.Count);
        Assert.Equal(2, allReport.TotalBookings);
        Assert.Equal(1, allReport.UniqueEmployees);
        Assert.Equal(1, allReport.TotalCancellations);

        // 5. Validation failures return 400 BadRequest
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adminClient.GetAsync("/api/locations/occupancy/report?startDate=invalid&endDate=2026-12-01")).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adminClient.GetAsync("/api/locations/occupancy/report?startDate=2026-12-10&endDate=2026-12-01")).StatusCode);
        Assert.Equal(
            HttpStatusCode.BadRequest,
            (await adminClient.GetAsync("/api/locations/occupancy/report?startDate=2026-01-01&endDate=2026-06-01")).StatusCode);
    }

    [Fact]
    public async Task GetDesks_RequiresApprovalFilter_IncludesRequiresApprovalFlagTrue()
    {
        await using var factory = new TestWebApplicationFactory();
        using var adminClient = factory.CreateAuthenticatedClient(
            email: "elena.rostova@acme-corp.internal",
            role: "admin");

        const string flaggedDeskId = "desk-flagged-approval";
        var createRes = await adminClient.PostAsJsonAsync(
            "/api/desks",
            new CreateDeskRequest(
                Code: "LDN-998",
                Name: "Flagged Unreserved Desk",
                LocationId: "loc-london",
                FloorId: "flr-ldn-4",
                ZoneId: "zn-ldn-focus",
                DeskType: DeskType.Standard,
                AllocationType: DeskAllocationType.Unreserved,
                DesignatedUserId: null,
                DesignatedUserName: null,
                DesignatedDepartment: null,
                RequiresApproval: true,
                Equipment: ["Monitor"],
                Status: DeskStatus.Active,
                Position: new DeskPosition(50, 50),
                Id: flaggedDeskId),
            JsonOptions);
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);

        var desks = await adminClient.GetFromJsonAsync<List<Desk>>(
            "/api/desks?locationId=loc-london&allocationType=requires_approval&limit=500",
            JsonOptions);
        Assert.NotNull(desks);
        Assert.Contains(desks, d => d.Id == flaggedDeskId);
        Assert.All(desks, d =>
            Assert.True(d.AllocationType == DeskAllocationType.RequiresApproval || d.RequiresApproval == true));
    }
}
