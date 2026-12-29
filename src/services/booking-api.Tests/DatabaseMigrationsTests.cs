using BookingApi.Data;
using BookingApi.Endpoints;
using BookingApi.Models;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace BookingApi.Tests;

public sealed class DatabaseMigrationsTests
{
    private static ServiceProvider BuildSqliteServiceProvider(SqliteConnection connection)
    {
        var services = new ServiceCollection();
        services.AddDbContext<DeskinationDbContext>(options =>
            options.UseSqlite(
                    connection,
                    sqlite => sqlite.MigrationsAssembly(typeof(DeskinationDbContext).Assembly.GetName().Name))
                // The Npgsql ModelSnapshot carries PostgreSQL annotations; compare strictly against Npgsql in the dedicated test above.
                .ConfigureWarnings(w => w.Ignore(RelationalEventId.PendingModelChangesWarning)));
        return services.BuildServiceProvider();
    }

    [Fact]
    public void DeskinationDbContext_PostgreSqlModel_HasMigrationsAndNoPendingModelChanges()
    {
        using var db = new DeskinationDbContextFactory().CreateDbContext([]);

        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);

        var migrations = db.Database.GetMigrations().ToList();
        Assert.NotEmpty(migrations);
        Assert.Contains(migrations, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));

        var migrationsAssembly = db.GetService<IMigrationsAssembly>();
        Assert.NotNull(migrationsAssembly.ModelSnapshot);

        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public void DeskinationDbContext_PostgreSqlIdempotentMigrationScript_CreatesExpectedSchemaAndHistory()
    {
        using var db = new DeskinationDbContextFactory().CreateDbContext([]);
        var migrator = db.GetService<IMigrator>();

        var script = migrator.GenerateScript(options: MigrationsSqlGenerationOptions.Idempotent);

        Assert.Contains("CREATE TABLE IF NOT EXISTS \"__EFMigrationsHistory\"", script);
        Assert.Contains("CREATE TABLE \"Users\"", script);
        Assert.Contains("CREATE TABLE \"Locations\"", script);
        Assert.Contains("CREATE TABLE \"Desks\"", script);
        Assert.Contains("CREATE TABLE \"Bookings\"", script);
        Assert.Contains("IX_Users_Email", script);
        Assert.Contains("IX_Desks_LocationId_FloorId", script);
        Assert.Contains("IX_Bookings_DeskId_Date", script);
        Assert.Contains("IX_Bookings_UserId_Date", script);
        Assert.Contains("IX_Bookings_Date_CreatedAt_Id_Desc", script);
        Assert.Contains("CREATE EXTENSION IF NOT EXISTS pg_trgm", script);
        Assert.Contains("ALTER COLUMN \"Equipment\" TYPE text[]", script);
        Assert.Contains("USING deskination_json_text_to_text_array(\"Equipment\")", script);
        Assert.Contains("DROP FUNCTION IF EXISTS deskination_json_text_to_text_array(text)", script);
        Assert.DoesNotContain("USING COALESCE(", script);
        Assert.Contains("deskination_equipment_text", script);
        Assert.Contains("IX_Users_Department_Lower", script);
        Assert.Contains("IX_Desks_Equipment_Trgm", script);
        Assert.Contains("IX_Desks_Code_Trgm", script);
        Assert.Contains("IX_Bookings_UserName_Trgm", script);
        Assert.Contains("IX_Bookings_ApprovalReason_Trgm", script);
        Assert.Contains("IX_Users_Name_Trgm", script);
        Assert.Contains("IX_Bookings_LocationId_Date_Analytics", script);
        Assert.Contains("IX_Bookings_UserId_Date_Analytics", script);
        Assert.Contains("INCLUDE (\"Status\", \"DeskId\", \"Slot\")", script);
        Assert.Contains("INCLUDE (\"Status\", \"DeskId\", \"DeskCode\", \"DeskName\", \"Slot\")", script);
        Assert.Contains("IX_Users_Role", script);
        Assert.Contains("IX_Desks_DesignatedUserId", script);
        Assert.Contains("IX_Desks_LocationId_Status", script);
        Assert.Contains("IX_Bookings_DeskId_Date_Active", script);
        Assert.Contains("IX_Bookings_UserId_Date_Active", script);
        Assert.Contains("IX_Bookings_LocationId_Date_Active", script);
        Assert.Contains("IX_Bookings_LocationId_FloorId_Date_Active", script);
        Assert.Contains("IX_Bookings_PendingApproval_Date_CreatedAt", script);
    }

    [Fact]
    public void DeskinationDbContext_PostgreSqlActiveBookingQueries_MatchPartialIndexPredicates()
    {
        using var db = new DeskinationDbContextFactory().CreateDbContext([]);

        var activeBookingsSql = db.Bookings
            .AsNoTracking()
            .Where(b =>
                b.LocationId == "loc-london" &&
                b.FloorId == "flr-ldn-4" &&
                b.Date == "2026-10-25" &&
                b.Status != BookingStatus.Cancelled &&
                b.Status != BookingStatus.Rejected)
            .ToQueryString();

        Assert.Contains("<> 'Cancelled'", activeBookingsSql, StringComparison.Ordinal);
        Assert.Contains("<> 'Rejected'", activeBookingsSql, StringComparison.Ordinal);

        var pendingSql = db.Bookings
            .AsNoTracking()
            .Where(b => b.Status == BookingStatus.PendingApproval)
            .OrderByDescending(b => b.Date)
            .ThenByDescending(b => b.CreatedAt)
            .ThenByDescending(b => b.Id)
            .ToQueryString();

        Assert.Contains("= 'PendingApproval'", pendingSql, StringComparison.Ordinal);

        var activeDesksSql = db.Desks
            .AsNoTracking()
            .Where(d => d.LocationId == "loc-london" && d.Status == DeskStatus.Active)
            .ToQueryString();

        Assert.Contains("\"LocationId\"", activeDesksSql, StringComparison.Ordinal);
        Assert.Contains("\"Status\" = 'Active'", activeDesksSql, StringComparison.Ordinal);

        var roleSql = db.Users
            .AsNoTracking()
            .Where(u => u.Role == Role.Manager)
            .ToQueryString();

        Assert.Contains("\"Role\" =", roleSql, StringComparison.Ordinal);
    }

    [Fact]
    public void DeskinationDbContext_PostgreSqlAnalyticsQueries_TranslateToSqlAggregations()
    {
        using var db = new DeskinationDbContextFactory().CreateDbContext([]);

        var occupancySql = BookingAnalyticsQueries
            .BuildOccupancyRangeQuery(db, "loc-london", "2026-10-01", "2026-10-30")
            .ToQueryString();

        Assert.Contains("GROUP BY", occupancySql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("COUNT(DISTINCT", occupancySql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Notes\"", occupancySql, StringComparison.Ordinal);

        var userQuery = db.Bookings.AsNoTracking().Where(b => b.UserId == "usr-sarah");

        var summarySql = BookingAnalyticsQueries
            .BuildUserStatsSummaryQuery(userQuery, "2026-10-25")
            .ToQueryString();

        Assert.Contains("COUNT(", summarySql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Notes\"", summarySql, StringComparison.Ordinal);
        Assert.DoesNotContain("\"ApprovalReason\"", summarySql, StringComparison.Ordinal);

        var topDeskSql = BookingAnalyticsQueries
            .BuildMostCommonDeskQuery(userQuery)
            .ToQueryString();

        Assert.Contains("GROUP BY", topDeskSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", topDeskSql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Notes\"", topDeskSql, StringComparison.Ordinal);
    }

    [Fact]
    public void DeskinationDbContext_PostgreSqlSearchQueries_TranslateToIndexFriendlySql()
    {
        using var db = new DeskinationDbContextFactory().CreateDbContext([]);
        var pattern = SearchQueryHelper.BuildContainsLikePattern("studio");
        var deptLower = "workplace operations";

        var desksSql = db.Desks.AsNoTracking()
            .Where(d =>
                EF.Functions.ILike(d.Code, pattern) ||
                EF.Functions.ILike(d.Name, pattern) ||
                (d.DesignatedUserName != null && EF.Functions.ILike(d.DesignatedUserName, pattern)) ||
                (d.DesignatedDepartment != null && EF.Functions.ILike(d.DesignatedDepartment, pattern)) ||
                EF.Functions.ILike(DeskinationDbContext.EquipmentSearchText(d.Equipment), pattern))
            .ToQueryString();

        Assert.Contains("ILIKE", desksSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("deskination_equipment_text(d.\"Equipment\") ILIKE", desksSql, StringComparison.OrdinalIgnoreCase);

        var usersDeptSql = db.Users.AsNoTracking()
            .Where(u => u.Department.ToLower() == deptLower)
            .ToQueryString();

        Assert.Contains("lower(u.\"Department\") =", usersDeptSql, StringComparison.OrdinalIgnoreCase);

        var usersSearchSql = db.Users.AsNoTracking()
            .Where(u =>
                EF.Functions.ILike(u.Name, pattern) ||
                EF.Functions.ILike(u.Email, pattern) ||
                EF.Functions.ILike(u.Department, pattern) ||
                EF.Functions.ILike(u.JobTitle, pattern))
            .ToQueryString();

        Assert.Contains("ILIKE", usersSearchSql, StringComparison.OrdinalIgnoreCase);

        var bookingsSearchSql = db.Bookings.AsNoTracking()
            .Where(b =>
                EF.Functions.ILike(b.UserName, pattern) ||
                EF.Functions.ILike(b.DeskCode, pattern) ||
                EF.Functions.ILike(b.UserDepartment, pattern) ||
                EF.Functions.ILike(b.LocationName, pattern) ||
                (b.ApprovalReason != null && EF.Functions.ILike(b.ApprovalReason, pattern)))
            .ToQueryString();

        Assert.Contains("ILIKE", bookingsSearchSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ApplyDatabaseMigrationsAsync_AppliesInitialCreateAndSeedsOnRelationalDatabase()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        using var provider = BuildSqliteServiceProvider(connection);

        await provider.ApplyDatabaseMigrationsAsync();
        await DeskinationSeeder.EnsureSeededAsync(provider);

        using (var verifyScope = provider.CreateScope())
        {
            var db = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();

            var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
            var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();

            Assert.Contains(applied, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
            Assert.Empty(pending);

            Assert.Equal(DeskinationSeeder.InitialUsers.Count, await db.Users.CountAsync());
            Assert.Equal(DeskinationSeeder.InitialLocations.Count, await db.Locations.CountAsync());
            Assert.Equal(DeskinationSeeder.InitialDesks.Count, await db.Desks.CountAsync());
            Assert.Equal(DeskinationSeeder.InitialBookings.Count, await db.Bookings.CountAsync());

            var london = await db.Locations.AsNoTracking().SingleAsync(l => l.Id == "loc-london");
            Assert.Equal(2, london.Floors.Count);
            Assert.Contains(london.Floors[0].Zones, z => z.Id == "zn-ldn-focus");

            var focusPod = await db.Desks.AsNoTracking().SingleAsync(d => d.Id == "desk-ldn-401");
            Assert.Equal(DeskType.QuietBooth, focusPod.DeskType);
            Assert.Equal(DeskStatus.Active, focusPod.Status);
            Assert.Equal(new DeskPosition(14, 22), focusPod.Position);
            Assert.NotEmpty(focusPod.Equipment);
        }

        // Re-running migration + seeding must be idempotent
        await provider.ApplyDatabaseMigrationsAsync();
        await DeskinationSeeder.EnsureSeededAsync(provider);

        using var recheckScope = provider.CreateScope();
        var recheckDb = recheckScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
        Assert.Equal(DeskinationSeeder.InitialUsers.Count, await recheckDb.Users.CountAsync());
        Assert.Equal(DeskinationSeeder.InitialBookings.Count, await recheckDb.Bookings.CountAsync());
    }

    [Fact]
    public async Task ApplyDatabaseMigrationsAsync_WhenAutoMigrateDisabled_LeavesMigrationsPending()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        using var provider = BuildSqliteServiceProvider(connection);
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:AutoMigrate"] = "false"
            })
            .Build();

        await provider.ApplyDatabaseMigrationsAsync(configuration);

        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();

        var applied = (await db.Database.GetAppliedMigrationsAsync()).ToList();
        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();

        Assert.Empty(applied);
        Assert.Contains(pending, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ApplyDatabaseMigrationsAsync_UpgradesLegacyEnsureCreatedSchemaWithoutDataLoss()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        using var provider = BuildSqliteServiceProvider(connection);

        // Simulate a legacy PostgreSQL/relational database created via EnsureCreatedAsync() without __EFMigrationsHistory
        using (var setupScope = provider.CreateScope())
        {
            var setupDb = setupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            await setupDb.Database.EnsureCreatedAsync();
            setupDb.Users.AddRange(DeskinationSeeder.InitialUsers);
            await setupDb.SaveChangesAsync();

            var historyExists = await setupDb.GetService<Microsoft.EntityFrameworkCore.Migrations.IHistoryRepository>()
                .ExistsAsync();
            Assert.False(historyExists);
        }

        await provider.ApplyDatabaseMigrationsAsync();

        using var verifyScope = provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();

        var applied = (await verifyDb.Database.GetAppliedMigrationsAsync()).ToList();
        var pending = (await verifyDb.Database.GetPendingMigrationsAsync()).ToList();

        Assert.Contains(applied, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Empty(pending);
        Assert.Equal(DeskinationSeeder.InitialUsers.Count, await verifyDb.Users.CountAsync());
        Assert.Contains(await verifyDb.Users.AsNoTracking().ToListAsync(), u => u.Id == "usr-admin-elena" && u.Role == Role.Admin);
    }

    [Fact]
    public async Task ApplyDatabaseMigrationsAsync_UpgradesLegacySchemaWhenHistoryTableExistsButIsEmpty()
    {
        await using var connection = new SqliteConnection("DataSource=:memory:");
        await connection.OpenAsync();

        using var provider = BuildSqliteServiceProvider(connection);

        using (var setupScope = provider.CreateScope())
        {
            var setupDb = setupScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();
            await setupDb.Database.EnsureCreatedAsync();
            setupDb.Users.AddRange(DeskinationSeeder.InitialUsers);
            await setupDb.SaveChangesAsync();

            var historyRepository = setupDb.GetService<IHistoryRepository>();
            await setupDb.Database.ExecuteSqlRawAsync(historyRepository.GetCreateIfNotExistsScript());
            Assert.True(await historyRepository.ExistsAsync());
            Assert.Empty(await setupDb.Database.GetAppliedMigrationsAsync());
        }

        await provider.ApplyDatabaseMigrationsAsync();

        using var verifyScope = provider.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<DeskinationDbContext>();

        var applied = (await verifyDb.Database.GetAppliedMigrationsAsync()).ToList();
        var pending = (await verifyDb.Database.GetPendingMigrationsAsync()).ToList();

        Assert.Contains(applied, m => m.EndsWith("_InitialCreate", StringComparison.Ordinal));
        Assert.Empty(pending);
        Assert.Equal(DeskinationSeeder.InitialUsers.Count, await verifyDb.Users.CountAsync());
    }

    [Fact]
    public void AddDeskinationDatabase_WithoutProviderSettingAndUnreachableHost_StillRegistersPostgreSql()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=127.0.0.1;Port=59999;Database=deskination;Username=deskination;Password=secret"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddDeskinationDatabase(configuration);

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<DeskinationDbContext>();

        Assert.Equal("Npgsql.EntityFrameworkCore.PostgreSQL", db.Database.ProviderName);
    }

    [Fact]
    public void AddDeskinationDatabase_WhenConnectionStringMissing_ThrowsInvalidOperationException()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = "   "
            })
            .Build();

        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddDeskinationDatabase(configuration));
        Assert.Contains("DefaultConnection", ex.Message);
    }

    [Theory]
    [InlineData("InMemory")]
    [InlineData("Sqlite")]
    public void AddDeskinationDatabase_WhenProviderIsInMemoryOrUnsupported_ThrowsInvalidOperationException(
        string providerSetting)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Database:Provider"] = providerSetting,
                ["ConnectionStrings:DefaultConnection"] =
                    "Host=localhost;Port=5432;Database=deskination;Username=deskination;Password=secret"
            })
            .Build();

        var services = new ServiceCollection();

        var ex = Assert.Throws<InvalidOperationException>(() => services.AddDeskinationDatabase(configuration));
        Assert.Contains(providerSetting, ex.Message);
    }

    [Fact]
    public void FloorValueComparison_ComparesStructurallyHashesConsistentlyAndIsolatesSnapshots()
    {
        static List<Floor> CreateSampleFloors(IReadOnlyList<FloorElement>? elements) =>
        [
            new(
                Id: "flr-1",
                LocationId: "loc-1",
                Name: "Level 1",
                Level: 1,
                Zones: [new Zone("zn-1", "flr-1", "Focus", "Z1", "Quiet zone")],
                Elements: elements)
        ];

        var elementsA = new List<FloorElement>
        {
            new("el-1", "Boardroom", FloorElementType.Room, 10, 20, 30, 15, "BR-1")
        };
        var elementsB = new List<FloorElement>
        {
            new("el-1", "Boardroom", FloorElementType.Room, 10, 20, 30, 15, "BR-1")
        };

        var floorsA = CreateSampleFloors(elementsA);
        var floorsB = CreateSampleFloors(elementsB);

        // Structural equality and identical hash codes for distinct instances
        Assert.True(FloorValueComparison.AreFloorsEqual(floorsA, floorsB));
        Assert.Equal(
            FloorValueComparison.GetFloorsHashCode(floorsA),
            FloorValueComparison.GetFloorsHashCode(floorsB));

        // Scalar difference
        var renamed = new List<Floor> { floorsA[0] with { Name = "Level 1 Renamed" } };
        Assert.False(FloorValueComparison.AreFloorsEqual(floorsA, renamed));

        // Zone difference
        var differentZone = new List<Floor>
        {
            floorsA[0] with { Zones = [new Zone("zn-1", "flr-1", "Collab", "Z1", "Team zone")] }
        };
        Assert.False(FloorValueComparison.AreFloorsEqual(floorsA, differentZone));

        // Elements null vs empty list are treated as distinct (matching JSON semantics)
        var nullElements = CreateSampleFloors(null);
        var emptyElements = CreateSampleFloors([]);
        Assert.False(FloorValueComparison.AreFloorsEqual(nullElements, emptyElements));
        Assert.NotEqual(
            FloorValueComparison.GetFloorsHashCode(nullElements),
            FloorValueComparison.GetFloorsHashCode(emptyElements));

        // Snapshot isolation when source outer/inner lists are mutated
        var mutableZones = new List<Zone> { new("zn-1", "flr-1", "Focus", "Z1", "Quiet zone") };
        var mutableElements = new List<FloorElement>
        {
            new("el-1", "Boardroom", FloorElementType.Room, 10, 20, 30, 15, "BR-1")
        };
        var source = new List<Floor>
        {
            new("flr-1", "loc-1", "Level 1", 1, mutableZones, mutableElements)
        };

        var snapshot = FloorValueComparison.SnapshotFloors(source);
        Assert.True(FloorValueComparison.AreFloorsEqual(source, snapshot));

        mutableElements.Add(new("el-2", "Kitchen", FloorElementType.Kitchen, 50, 50, 10, 10));
        Assert.False(FloorValueComparison.AreFloorsEqual(source, snapshot));
        Assert.Single(snapshot[0].Elements!);

        mutableZones.Clear();
        Assert.Single(snapshot[0].Zones);

        source.Clear();
        Assert.Single(snapshot);
    }
}
