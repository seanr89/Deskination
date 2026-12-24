using System.Collections.Concurrent;
using System.Data.Common;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.RegularExpressions;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BookingApi.Tests;

public sealed class SqlCommandCaptureInterceptor : DbCommandInterceptor
{
    private readonly ConcurrentQueue<string> _commands = new();

    public void Clear()
    {
        while (_commands.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyList<string> Snapshot() => _commands.ToArray();

    private void Record(DbCommand command) => _commands.Enqueue(command.CommandText);

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        Record(command);
        return base.ReaderExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<int> NonQueryExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result)
    {
        Record(command);
        return base.NonQueryExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<int> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
    }

    public override InterceptionResult<object> ScalarExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result)
    {
        Record(command);
        return base.ScalarExecuting(command, eventData, result);
    }

    public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<object> result,
        CancellationToken cancellationToken = default)
    {
        Record(command);
        return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
    }
}

public sealed class SqlCaptureWebApplicationFactory : WebApplicationFactory<Program>
{
    public SqlCommandCaptureInterceptor SqlCapture { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("Database:Provider", "PostgreSQL");
        builder.UseSetting(
            "ConnectionStrings:DefaultConnection",
            "Host=localhost;Port=5432;Database=deskination_perf_test;Username=deskination;Password=test");

        builder.ConfigureTestServices(services =>
        {
            var dbContextRegistrations = services
                .Where(d =>
                    d.ServiceType == typeof(DbContextOptions) ||
                    d.ServiceType == typeof(DeskinationDbContext) ||
                    (d.ServiceType.IsGenericType &&
                     d.ServiceType.GenericTypeArguments.Contains(typeof(DeskinationDbContext))))
                .ToList();

            foreach (var descriptor in dbContextRegistrations)
            {
                services.Remove(descriptor);
            }

            services.AddSingleton(_ =>
            {
                var connection = new SqliteConnection("DataSource=:memory:");
                connection.Open();
                return connection;
            });

            services.AddDbContext<DeskinationDbContext>((sp, options) =>
            {
                var connection = sp.GetRequiredService<SqliteConnection>();
                options.UseSqlite(
                        connection,
                        sqlite => sqlite.MigrationsAssembly(typeof(DeskinationDbContext).Assembly.GetName().Name))
                    .AddInterceptors(SqlCapture)
                    .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning));
            });

            services
                .AddAuthentication(options =>
                {
                    options.DefaultAuthenticateScheme = TestAuthHandler.SchemeName;
                    options.DefaultChallengeScheme = TestAuthHandler.SchemeName;
                    options.DefaultForbidScheme = TestAuthHandler.SchemeName;
                    options.DefaultScheme = TestAuthHandler.SchemeName;
                })
                .AddScheme<AuthenticationSchemeOptions, TestAuthHandler>(
                    TestAuthHandler.SchemeName,
                    _ => { });
        });
    }

    public HttpClient CreateAuthenticatedClient(
        string email,
        string role = "employee",
        string? uid = null,
        string? displayName = null)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add(TestAuthHandler.EmailHeader, email);
        client.DefaultRequestHeaders.Add(TestAuthHandler.RoleHeader, role);
        if (!string.IsNullOrWhiteSpace(uid))
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.UidHeader, uid);
        }

        if (!string.IsNullOrWhiteSpace(displayName))
        {
            client.DefaultRequestHeaders.Add(TestAuthHandler.NameHeader, displayName);
        }

        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue(TestAuthHandler.SchemeName, "test-token");
        return client;
    }

    public async Task EnsureSeededAsync()
    {
        await Services.ApplyDatabaseMigrationsAsync();
        await DeskinationSeeder.EnsureSeededAsync(Services);
    }
}

public sealed class QueryPerformanceOptimizationTests(SqlCaptureWebApplicationFactory factory)
    : IClassFixture<SqlCaptureWebApplicationFactory>
{
    private static bool IsSelectFromTable(string sql, string tableName) =>
        Regex.IsMatch(sql, $@"\bSELECT\b[\s\S]*?\bFROM\s+""{Regex.Escape(tableName)}""", RegexOptions.IgnoreCase);

    private static bool IsUpdateTable(string sql, string tableName) =>
        Regex.IsMatch(sql, $@"^\s*UPDATE\s+""{Regex.Escape(tableName)}""", RegexOptions.IgnoreCase);

    private static string ExtractUpdateSetClause(string sql)
    {
        var match = Regex.Match(sql, @"\bSET\b([\s\S]*?)(\bWHERE\b|$)", RegexOptions.IgnoreCase);
        Assert.True(match.Success, $"Expected UPDATE SET clause in SQL: {sql}");
        return match.Groups[1].Value;
    }

    private static string FutureWeekday(int daysAhead) =>
        BookingDomainRules.GetTodayUtcDate().AddDays(daysAhead).ToString("yyyy-MM-dd");

    [Fact]
    public async Task DbPromotedAdminAndOwnerEndpoints_ResolveUserOnceWithoutCrossColumnOr()
    {
        await factory.EnsureSeededAsync();

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var adminEmail = $"db.admin.{suffix}@acme-corp.internal";
        var ownerEmail = $"db.owner.{suffix}@acme-corp.internal";
        var date1 = FutureWeekday(4);
        var date2 = FutureWeekday(5);
        var approveBookingId = $"req-perf-app-{suffix}";
        var rejectBookingId = $"req-perf-rej-{suffix}";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Users.AddRange(
                new User($"usr-db-admin-{suffix}", "DB Admin", adminEmail, Role.Admin, "Ops", "Admin", "bg-blue-600"),
                new User($"usr-db-owner-{suffix}", "DB Owner", ownerEmail, Role.Owner, "Exec", "Owner", "bg-slate-900"));
            db.Bookings.AddRange(
                new Booking(approveBookingId, "dsk-ldn-01", "LDN-01", "Desk 1", "loc-london", "London", "flr-ldn-4", "Floor 4", "usr-marcus", "Marcus", "marcus@acme-corp.internal", "Eng", date1, SlotType.Morning, BookingStatus.PendingApproval, DateTimeOffset.UtcNow.ToString("O")),
                new Booking(rejectBookingId, "dsk-ldn-01", "LDN-01", "Desk 1", "loc-london", "London", "flr-ldn-4", "Floor 4", "usr-marcus", "Marcus", "marcus@acme-corp.internal", "Eng", date2, SlotType.Afternoon, BookingStatus.PendingApproval, DateTimeOffset.UtcNow.ToString("O")));
            await db.SaveChangesAsync();
        }

        // Token role is "employee" so authorization handlers MUST query the DB.
        var dbAdminClient = factory.CreateAuthenticatedClient(adminEmail, role: "employee", uid: $"uid-admin-{suffix}");
        var dbOwnerClient = factory.CreateAuthenticatedClient(ownerEmail, role: "employee", uid: $"uid-owner-{suffix}");

        // 1. GET /api/auth/admin-check
        factory.SqlCapture.Clear();
        var adminCheckRes = await dbAdminClient.GetAsync("/api/auth/admin-check");
        Assert.Equal(HttpStatusCode.OK, adminCheckRes.StatusCode);
        AssertSingleUserSelectWithoutCrossColumnOr(factory.SqlCapture.Snapshot(), "GET /api/auth/admin-check");

        // 2. GET /api/auth/owner-check
        factory.SqlCapture.Clear();
        var ownerCheckRes = await dbOwnerClient.GetAsync("/api/auth/owner-check");
        Assert.Equal(HttpStatusCode.OK, ownerCheckRes.StatusCode);
        AssertSingleUserSelectWithoutCrossColumnOr(factory.SqlCapture.Snapshot(), "GET /api/auth/owner-check");

        // 3. POST /api/users (note: endpoint also runs FindUserByEmailOrIdsAsync to check target user existence)
        factory.SqlCapture.Clear();
        var createUserRes = await dbAdminClient.PostAsJsonAsync("/api/users", new CreateUserRequest(
            Id: null,
            Name: "Perf Target User",
            Email: $"target.{suffix}@acme-corp.internal",
            Role: Role.Employee,
            Department: "QA",
            JobTitle: "Tester"));
        Assert.Equal(HttpStatusCode.Created, createUserRes.StatusCode);
        var userSelectsForPost = factory.SqlCapture.Snapshot().Where(s => IsSelectFromTable(s, "Users")).ToList();
        // 1 for caller auth/endpoint (cached) + 1 for target user lookup
        Assert.Equal(2, userSelectsForPost.Count);
        foreach (var sql in userSelectsForPost)
        {
            AssertNoCrossColumnEmailIdOr(sql, "POST /api/users");
        }

        // 4. POST /api/bookings/{id}/approve
        factory.SqlCapture.Clear();
        var approveRes = await dbAdminClient.PostAsJsonAsync($"/api/bookings/{approveBookingId}/approve", new ApproveBookingRequest("Looks good"));
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        AssertSingleUserSelectWithoutCrossColumnOr(factory.SqlCapture.Snapshot(), "POST /api/bookings/{id}/approve");

        // 5. POST /api/bookings/{id}/reject
        factory.SqlCapture.Clear();
        var rejectRes = await dbAdminClient.PostAsJsonAsync($"/api/bookings/{rejectBookingId}/reject", new RejectBookingRequest("Conflict"));
        Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);
        AssertSingleUserSelectWithoutCrossColumnOr(factory.SqlCapture.Snapshot(), "POST /api/bookings/{id}/reject");
    }

    private static void AssertSingleUserSelectWithoutCrossColumnOr(IReadOnlyList<string> sqls, string context)
    {
        var userSelects = sqls.Where(s => IsSelectFromTable(s, "Users")).ToList();
        Assert.True(userSelects.Count <= 1, $"{context}: expected <= 1 SELECT from Users, got {userSelects.Count}:\n{string.Join("\n---\n", userSelects)}");
        foreach (var sql in userSelects)
        {
            AssertNoCrossColumnEmailIdOr(sql, context);
        }
    }

    private static void AssertNoCrossColumnEmailIdOr(string sql, string context)
    {
        var whereIdx = sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase);
        if (whereIdx < 0)
        {
            return;
        }

        var whereClause = sql[whereIdx..];
        var hasBothColumnsWithOr =
            whereClause.Contains("\"Email\"", StringComparison.Ordinal) &&
            whereClause.Contains("\"Id\"", StringComparison.Ordinal) &&
            Regex.IsMatch(whereClause, @"\bOR\b", RegexOptions.IgnoreCase);
        Assert.False(hasBothColumnsWithOr, $"{context}: unexpected cross-column OR in Users lookup SQL: {sql}");
    }

    [Fact]
    public async Task BookingCreateUpdateApprove_UseSingleCombinedConflictQuery()
    {
        await factory.EnsureSeededAsync();

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var deskId = $"dsk-comb-{suffix}";
        var userEmail = $"comb.user.{suffix}@acme-corp.internal";
        var userId = $"usr-comb-{suffix}";
        var createDate = FutureWeekday(6);
        var approveDate = FutureWeekday(7);
        var pendingBookingId = $"req-comb-{suffix}";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Users.Add(new User(userId, "Comb User", userEmail, Role.Employee, "Eng", "Dev", "bg-indigo-600"));
            db.Desks.Add(new Desk(
                deskId, $"CB-{suffix}", "Comb Desk", "loc-london", "flr-ldn-4", "zn-ldn-focus",
                DeskType.Standard, DeskAllocationType.Unreserved, null, null, null, false,
                ["Monitor"], DeskStatus.Active, new DeskPosition(20, 20)));
            db.Bookings.Add(new Booking(
                pendingBookingId, deskId, $"CB-{suffix}", "Comb Desk", "loc-london", "London", "flr-ldn-4", "Floor 4",
                userId, "Comb User", userEmail, "Eng", approveDate, SlotType.Morning, BookingStatus.PendingApproval,
                DateTimeOffset.UtcNow.ToString("O")));
            await db.SaveChangesAsync();
        }

        var employeeClient = factory.CreateAuthenticatedClient(userEmail, role: "employee", uid: userId);
        var adminClient = factory.CreateAuthenticatedClient("elena.rostova@acme-corp.internal", role: "admin");

        // 1. POST /api/bookings -> 1 SELECT on Bookings
        factory.SqlCapture.Clear();
        var createRes = await employeeClient.PostAsJsonAsync("/api/bookings", new CreateBookingRequest(
            DeskId: deskId,
            Date: createDate,
            Slot: SlotType.Morning,
            Notes: "Morning session"));
        Assert.Equal(HttpStatusCode.Created, createRes.StatusCode);
        var createBookingSelects = factory.SqlCapture.Snapshot().Where(s => IsSelectFromTable(s, "Bookings")).ToList();
        Assert.Single(createBookingSelects);

        var created = await createRes.Content.ReadFromJsonAsync<BookingActionResponse>();
        Assert.NotNull(created?.Booking);

        // 2. PUT /api/bookings/{id} (slot change) -> 2 SELECTs on Bookings (1 fetch existing + 1 combined conflict query)
        factory.SqlCapture.Clear();
        var updateRes = await employeeClient.PutAsJsonAsync($"/api/bookings/{created!.Booking!.Id}", new UpdateBookingRequest(
            Slot: SlotType.Afternoon,
            Notes: "Moved to afternoon"));
        Assert.Equal(HttpStatusCode.OK, updateRes.StatusCode);
        var updateBookingSelects = factory.SqlCapture.Snapshot().Where(s => IsSelectFromTable(s, "Bookings")).ToList();
        Assert.Equal(2, updateBookingSelects.Count);

        // 3. POST /api/bookings/{id}/approve -> 2 SELECTs on Bookings (1 fetch existing + 1 combined conflict query)
        factory.SqlCapture.Clear();
        var approveRes = await adminClient.PostAsJsonAsync($"/api/bookings/{pendingBookingId}/approve", new ApproveBookingRequest("Approved"));
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        var approveBookingSelects = factory.SqlCapture.Snapshot().Where(s => IsSelectFromTable(s, "Bookings")).ToList();
        Assert.Equal(2, approveBookingSelects.Count);
    }

    [Fact]
    public async Task BookingStatusTransitions_EmitTargetedColumnUpdatesOnly()
    {
        await factory.EnsureSeededAsync();

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var deskId = $"dsk-upd-{suffix}";
        var userEmail = $"upd.user.{suffix}@acme-corp.internal";
        var userId = $"usr-upd-{suffix}";
        var date = FutureWeekday(8);
        var confirmedId = $"bkg-upd-conf-{suffix}";
        var pendingApproveId = $"req-upd-app-{suffix}";
        var pendingRejectId = $"req-upd-rej-{suffix}";
        var cancelId = $"bkg-upd-cxl-{suffix}";

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Users.Add(new User(userId, "Update User", userEmail, Role.Employee, "Eng", "Dev", "bg-indigo-600"));
            db.Desks.Add(new Desk(
                deskId, $"UP-{suffix}", "Update Desk", "loc-london", "flr-ldn-4", "zn-ldn-focus",
                DeskType.Standard, DeskAllocationType.Unreserved, null, null, null, false,
                ["Monitor"], DeskStatus.Active, new DeskPosition(30, 30)));
            var now = DateTimeOffset.UtcNow.ToString("O");
            db.Bookings.AddRange(
                new Booking(confirmedId, deskId, $"UP-{suffix}", "Update Desk", "loc-london", "London", "flr-ldn-4", "Floor 4", userId, "Update User", userEmail, "Eng", date, SlotType.Morning, BookingStatus.Confirmed, now),
                new Booking(pendingApproveId, deskId, $"UP-{suffix}", "Update Desk", "loc-london", "London", "flr-ldn-4", "Floor 4", userId, "Update User", userEmail, "Eng", FutureWeekday(9), SlotType.Morning, BookingStatus.PendingApproval, now),
                new Booking(pendingRejectId, deskId, $"UP-{suffix}", "Update Desk", "loc-london", "London", "flr-ldn-4", "Floor 4", userId, "Update User", userEmail, "Eng", FutureWeekday(10), SlotType.Morning, BookingStatus.PendingApproval, now),
                new Booking(cancelId, deskId, $"UP-{suffix}", "Update Desk", "loc-london", "London", "flr-ldn-4", "Floor 4", userId, "Update User", userEmail, "Eng", FutureWeekday(11), SlotType.Morning, BookingStatus.Confirmed, now));
            await db.SaveChangesAsync();
        }

        var userClient = factory.CreateAuthenticatedClient(userEmail, role: "employee", uid: userId);
        var adminClient = factory.CreateAuthenticatedClient("elena.rostova@acme-corp.internal", role: "admin");
        string[] untouchedColumns = ["\"DeskCode\"", "\"LocationName\"", "\"UserEmail\"", "\"CreatedAt\""];

        // PUT update
        factory.SqlCapture.Clear();
        var putRes = await userClient.PutAsJsonAsync($"/api/bookings/{confirmedId}", new UpdateBookingRequest(Slot: SlotType.Afternoon, Notes: "Updated note"));
        Assert.Equal(HttpStatusCode.OK, putRes.StatusCode);
        AssertTargetedUpdate(factory.SqlCapture.Snapshot(), untouchedColumns, ["\"Slot\"", "\"Notes\""], "PUT /api/bookings/{id}");

        // Check-in
        factory.SqlCapture.Clear();
        var checkInRes = await userClient.PostAsync($"/api/bookings/{confirmedId}/check-in", null);
        Assert.Equal(HttpStatusCode.OK, checkInRes.StatusCode);
        AssertTargetedUpdate(factory.SqlCapture.Snapshot(), untouchedColumns, ["\"Status\"", "\"CheckInAt\""], "POST /api/bookings/{id}/check-in");

        // Approve
        factory.SqlCapture.Clear();
        var approveRes = await adminClient.PostAsJsonAsync($"/api/bookings/{pendingApproveId}/approve", new ApproveBookingRequest("OK"));
        Assert.Equal(HttpStatusCode.OK, approveRes.StatusCode);
        AssertTargetedUpdate(factory.SqlCapture.Snapshot(), untouchedColumns, ["\"Status\"", "\"ReviewedBy\"", "\"ReviewedAt\"", "\"ReviewNotes\""], "POST /api/bookings/{id}/approve");

        // Reject
        factory.SqlCapture.Clear();
        var rejectRes = await adminClient.PostAsJsonAsync($"/api/bookings/{pendingRejectId}/reject", new RejectBookingRequest("No"));
        Assert.Equal(HttpStatusCode.OK, rejectRes.StatusCode);
        AssertTargetedUpdate(factory.SqlCapture.Snapshot(), untouchedColumns, ["\"Status\"", "\"ReviewedBy\"", "\"ReviewedAt\"", "\"ReviewNotes\""], "POST /api/bookings/{id}/reject");

        // Cancel
        factory.SqlCapture.Clear();
        var cancelRes = await userClient.PostAsJsonAsync($"/api/bookings/{cancelId}/cancel", new CancelBookingRequest("Changed plans"));
        Assert.Equal(HttpStatusCode.OK, cancelRes.StatusCode);
        AssertTargetedUpdate(factory.SqlCapture.Snapshot(), untouchedColumns, ["\"Status\"", "\"CancelledAt\"", "\"Notes\""], "POST /api/bookings/{id}/cancel");

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
        Assert.Equal(BookingStatus.CheckedIn, (await verifyDb.Bookings.FindAsync(confirmedId))!.Status);
        Assert.Equal(SlotType.Afternoon, (await verifyDb.Bookings.FindAsync(confirmedId))!.Slot);
        Assert.Equal(BookingStatus.Confirmed, (await verifyDb.Bookings.FindAsync(pendingApproveId))!.Status);
        Assert.Equal(BookingStatus.Rejected, (await verifyDb.Bookings.FindAsync(pendingRejectId))!.Status);
        Assert.Equal(BookingStatus.Cancelled, (await verifyDb.Bookings.FindAsync(cancelId))!.Status);
    }

    private static void AssertTargetedUpdate(
        IReadOnlyList<string> sqls,
        string[] forbiddenColumns,
        string[] expectedColumns,
        string context)
    {
        var updates = sqls.Where(s => IsUpdateTable(s, "Bookings")).ToList();
        Assert.Single(updates);
        var setClause = ExtractUpdateSetClause(updates[0]);

        foreach (var expected in expectedColumns)
        {
            Assert.True(setClause.Contains(expected, StringComparison.Ordinal), $"{context}: expected {expected} in SET clause: {setClause}");
        }

        foreach (var forbidden in forbiddenColumns)
        {
            Assert.False(setClause.Contains(forbidden, StringComparison.Ordinal), $"{context}: unexpected unchanged column {forbidden} in SET clause: {setClause}");
        }
    }

    [Fact]
    public async Task UpdateLocation_RenamingMultipleFloors_ExecutesSingleBatchedBookingUpdate()
    {
        await factory.EnsureSeededAsync();

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var locId = $"loc-batch-{suffix}";
        var flr1Id = $"flr-batch-1-{suffix}";
        var flr2Id = $"flr-batch-2-{suffix}";
        var flr3Id = $"flr-batch-3-{suffix}";
        var bkg1Id = $"bkg-batch-1-{suffix}";
        var bkg2Id = $"bkg-batch-2-{suffix}";
        var bkg3Id = $"bkg-batch-3-{suffix}";

        var location = new Location(
            locId, "Batch HQ", "Dublin", "Ireland", "1 Main St", "Europe/Dublin",
            [
                new Floor(flr1Id, locId, "Old Floor 1", 1, []),
                new Floor(flr2Id, locId, "Old Floor 2", 2, []),
                new Floor(flr3Id, locId, "Stable Floor 3", 3, [])
            ],
            30, "08:00 - 18:00", "Test hub");

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Locations.Add(location);
            var now = DateTimeOffset.UtcNow.ToString("O");
            var date = FutureWeekday(12);
            db.Bookings.AddRange(
                new Booking(bkg1Id, $"dsk-b1-{suffix}", "B-1", "Desk B1", locId, "Batch HQ", flr1Id, "Old Floor 1", "usr-marcus", "Marcus", "marcus@acme-corp.internal", "Eng", date, SlotType.Morning, BookingStatus.Confirmed, now),
                new Booking(bkg2Id, $"dsk-b2-{suffix}", "B-2", "Desk B2", locId, "Batch HQ", flr2Id, "Old Floor 2", "usr-marcus", "Marcus", "marcus@acme-corp.internal", "Eng", date, SlotType.Afternoon, BookingStatus.Confirmed, now),
                new Booking(bkg3Id, $"dsk-b3-{suffix}", "B-3", "Desk B3", locId, "Batch HQ", flr3Id, "Stable Floor 3", "usr-marcus", "Marcus", "marcus@acme-corp.internal", "Eng", FutureWeekday(13), SlotType.FullDay, BookingStatus.Confirmed, now));
            await db.SaveChangesAsync();
        }

        var adminClient = factory.CreateAuthenticatedClient("elena.rostova@acme-corp.internal", role: "admin");
        var updatedLocation = location with
        {
            Floors =
            [
                location.Floors[0] with { Name = "New Floor 1" },
                location.Floors[1] with { Name = "New Floor 2" },
                location.Floors[2]
            ]
        };

        factory.SqlCapture.Clear();
        var res = await adminClient.PutAsJsonAsync($"/api/locations/{locId}", updatedLocation);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);

        var bookingUpdates = factory.SqlCapture.Snapshot().Where(s => IsUpdateTable(s, "Bookings")).ToList();
        Assert.Single(bookingUpdates);

        using var verifyScope = factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
        Assert.Equal("New Floor 1", (await verifyDb.Bookings.FindAsync(bkg1Id))!.FloorName);
        Assert.Equal("New Floor 2", (await verifyDb.Bookings.FindAsync(bkg2Id))!.FloorName);
        Assert.Equal("Stable Floor 3", (await verifyDb.Bookings.FindAsync(bkg3Id))!.FloorName);
    }

    [Fact]
    public async Task GetDesksAvailability_SkipsUserLookupWhenNoDesignatedDesks_AndHandlesDesignatedCorrectly()
    {
        await factory.EnsureSeededAsync();

        var suffix = Guid.NewGuid().ToString("N")[..6];
        var locId = $"loc-avail-{suffix}";
        var unreservedFloor = $"flr-unres-{suffix}";
        var designatedFloor = $"flr-desig-{suffix}";
        var unreservedDesk = $"dsk-unres-{suffix}";
        var designatedDesk = $"dsk-desig-{suffix}";
        var callerId = $"usr-caller-{suffix}";
        var callerEmail = $"caller.{suffix}@acme-corp.internal";
        var date = FutureWeekday(14);

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            db.Users.Add(new User(callerId, "Avail Caller", callerEmail, Role.Employee, "Eng", "Dev", "bg-indigo-600"));
            db.Desks.AddRange(
                new Desk(unreservedDesk, $"UN-{suffix}", "Unreserved Desk", locId, unreservedFloor, "zn-1",
                    DeskType.Standard, DeskAllocationType.Unreserved, null, null, null, false,
                    ["Monitor"], DeskStatus.Active, new DeskPosition(10, 10)),
                new Desk(designatedDesk, $"DS-{suffix}", "Designated Desk", locId, designatedFloor, "zn-2",
                    DeskType.Standard, DeskAllocationType.Designated, "usr-other-person", "Other Person", null, false,
                    ["Monitor"], DeskStatus.Active, new DeskPosition(20, 20)));
            db.Bookings.Add(new Booking(
                $"bkg-av-{suffix}", unreservedDesk, $"UN-{suffix}", "Unreserved Desk", locId, "Avail HQ", unreservedFloor, "Unreserved Floor",
                "usr-marcus", "Marcus", "marcus@acme-corp.internal", "Eng", date, SlotType.Morning, BookingStatus.Confirmed,
                DateTimeOffset.UtcNow.ToString("O")));
            await db.SaveChangesAsync();
        }

        var client = factory.CreateAuthenticatedClient(callerEmail, role: "employee", uid: callerId);

        // 1. Batch availability on floor with NO designated desks -> 0 SELECTs from Users
        factory.SqlCapture.Clear();
        var res = await client.GetAsync($"/api/desks/availability?locationId={locId}&floorId={unreservedFloor}&date={date}");
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        Assert.DoesNotContain(factory.SqlCapture.Snapshot(), s => IsSelectFromTable(s, "Users"));

        var map = await res.Content.ReadFromJsonAsync<Dictionary<string, SlotAvailability>>();
        Assert.NotNull(map);
        Assert.False(map![unreservedDesk].Morning);
        Assert.True(map[unreservedDesk].Afternoon);
        Assert.False(map[unreservedDesk].IsDesignatedToOther);

        // 2. Single desk availability on unreserved desk -> 0 SELECTs from Users
        factory.SqlCapture.Clear();
        var singleUnresRes = await client.GetAsync($"/api/desks/{unreservedDesk}/availability?date={date}");
        Assert.Equal(HttpStatusCode.OK, singleUnresRes.StatusCode);
        Assert.DoesNotContain(factory.SqlCapture.Snapshot(), s => IsSelectFromTable(s, "Users"));

        // 3. Batch availability on floor WITH designated desk -> resolves caller in 1 SELECT and flags IsDesignatedToOther
        factory.SqlCapture.Clear();
        var desigRes = await client.GetAsync($"/api/desks/availability?locationId={locId}&floorId={designatedFloor}&date={date}");
        Assert.Equal(HttpStatusCode.OK, desigRes.StatusCode);
        Assert.Single(factory.SqlCapture.Snapshot(), s => IsSelectFromTable(s, "Users"));

        var desigMap = await desigRes.Content.ReadFromJsonAsync<Dictionary<string, SlotAvailability>>();
        Assert.NotNull(desigMap);
        Assert.True(desigMap![designatedDesk].IsDesignatedToOther);
        Assert.Equal("Other Person", desigMap[designatedDesk].DesignatedUser);
    }
}
