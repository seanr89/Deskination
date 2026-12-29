using System.Globalization;
using System.Text.Json;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BookingApi.Data;

public sealed class DeskinationDbContext(DbContextOptions<DeskinationDbContext> options)
    : DbContext(options)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DictionaryKeyPolicy = JsonNamingPolicy.CamelCase
    };

    public DbSet<User> Users => Set<User>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Desk> Desks => Set<Desk>();
    public DbSet<Booking> Bookings => Set<Booking>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        var floorsConverter = new ValueConverter<IReadOnlyList<Floor>, string>(
            v => JsonSerializer.Serialize(v, JsonOptions),
            v => JsonSerializer.Deserialize<List<Floor>>(v, JsonOptions) ?? new List<Floor>()
        );

        var floorsComparer = new ValueComparer<IReadOnlyList<Floor>>(
            (a, b) => FloorValueComparison.AreFloorsEqual(a, b),
            v => FloorValueComparison.GetFloorsHashCode(v),
            v => FloorValueComparison.SnapshotFloors(v)
        );

        var positionConverter = new ValueConverter<DeskPosition, string>(
            v => JsonSerializer.Serialize(v, JsonOptions),
            v => JsonSerializer.Deserialize<DeskPosition>(v, JsonOptions) ?? new DeskPosition(50, 50)
        );

        var positionComparer = new ValueComparer<DeskPosition>(
            (a, b) => a == b,
            v => v.GetHashCode(),
            v => new DeskPosition(v.X, v.Y)
        );

        modelBuilder.Entity<User>(b =>
        {
            b.HasKey(u => u.Id);
            b.HasIndex(u => u.Email).IsUnique();
            b.HasIndex(u => u.ManagerId);
            b.HasIndex(u => u.Role);
            b.Property(u => u.Role).HasConversion<string>();
            b.HasOne<User>()
                .WithMany()
                .HasForeignKey(u => u.ManagerId)
                .OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Location>(b =>
        {
            b.HasKey(l => l.Id);
            b.Property(l => l.Floors)
                .HasColumnType("jsonb")
                .HasConversion(floorsConverter)
                .Metadata.SetValueComparer(floorsComparer);
        });

        modelBuilder.Entity<Desk>(b =>
        {
            b.HasKey(d => d.Id);
            b.HasIndex(d => new { d.LocationId, d.FloorId });
            b.HasIndex(d => new { d.LocationId, d.Status });
            b.HasIndex(d => d.DesignatedUserId)
                .HasFilter("\"DesignatedUserId\" IS NOT NULL");
            b.Property(d => d.DeskType).HasConversion<string>();
            b.Property(d => d.AllocationType).HasConversion<string>();
            b.Property(d => d.Status).HasConversion<string>();
            b.Property(d => d.Position)
                .HasConversion(positionConverter)
                .Metadata.SetValueComparer(positionComparer);
        });

        modelBuilder.Entity<Booking>(b =>
        {
            b.HasKey(bk => bk.Id);
            b.HasIndex(bk => new { bk.DeskId, bk.Date });
            b.HasIndex(bk => new { bk.UserId, bk.Date });
            b.HasIndex(bk => new { bk.LocationId, bk.Date });
            b.HasIndex(bk => bk.Date);
            b.HasIndex(bk => new { bk.Date, bk.CreatedAt, bk.Id })
                .IsDescending(true, true, true)
                .HasDatabaseName("IX_Bookings_Date_CreatedAt_Id_Desc");
            b.HasIndex(bk => new { bk.DeskId, bk.Date }, "IX_Bookings_DeskId_Date_Active")
                .HasFilter("\"Status\" <> 'Cancelled' AND \"Status\" <> 'Rejected'");
            b.HasIndex(bk => new { bk.UserId, bk.Date }, "IX_Bookings_UserId_Date_Active")
                .HasFilter("\"Status\" <> 'Cancelled' AND \"Status\" <> 'Rejected'");
            b.HasIndex(bk => new { bk.LocationId, bk.Date }, "IX_Bookings_LocationId_Date_Active")
                .HasFilter("\"Status\" <> 'Cancelled' AND \"Status\" <> 'Rejected'");
            b.HasIndex(bk => new { bk.LocationId, bk.FloorId, bk.Date }, "IX_Bookings_LocationId_FloorId_Date_Active")
                .HasFilter("\"Status\" <> 'Cancelled' AND \"Status\" <> 'Rejected'");
            b.HasIndex(bk => new { bk.Date, bk.CreatedAt, bk.Id }, "IX_Bookings_PendingApproval_Date_CreatedAt")
                .IsDescending(true, true, true)
                .HasFilter("\"Status\" = 'PendingApproval'");
            b.Property(bk => bk.Slot).HasConversion<string>();
            b.Property(bk => bk.Status).HasConversion<string>();
        });

        if (Database.IsNpgsql())
        {
            var equipmentSearchMethod = typeof(DeskinationDbContext).GetMethod(
                nameof(EquipmentSearchText),
                [typeof(IReadOnlyList<string>)])!;

            modelBuilder.HasDbFunction(equipmentSearchMethod)
                .HasName("deskination_equipment_text");
        }
    }

    public static string EquipmentSearchText(IReadOnlyList<string> equipment) =>
        string.Join('\n', equipment);
}

public static class BookingDomainRules
{
    public static DateOnly GetTodayUtcDate() =>
        DateOnly.FromDateTime(DateTime.UtcNow);

    public static string GetTodayUtcDateString() =>
        DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static bool TryParseIsoDate(string? value, out DateOnly parsedDate) =>
        DateOnly.TryParseExact(
            value?.Trim(),
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out parsedDate);

    public static bool IsValidDeskPosition(DeskPosition? position) =>
        position is not null &&
        double.IsFinite(position.X) &&
        double.IsFinite(position.Y) &&
        position.X >= 0 &&
        position.X <= 100 &&
        position.Y >= 0 &&
        position.Y <= 100;

    public static bool IsValidDeskRotation(int? rotation) =>
        rotation is null or 0 or 90 or 180 or 270;

    public static bool SlotsOverlap(SlotType existing, SlotType requested) =>
        existing == SlotType.FullDay ||
        requested == SlotType.FullDay ||
        existing == requested;

    public static bool IsActiveBooking(BookingStatus status) =>
        status != BookingStatus.Cancelled && status != BookingStatus.Rejected;

    public sealed record DeskAvailabilityDescriptor(
        string Id,
        DeskAllocationType? AllocationType,
        string? DesignatedUserId,
        string? DesignatedUserName,
        string? DesignatedDepartment,
        bool? RequiresApproval
    );

    public sealed record BookingSlotProjection(
        string DeskId,
        SlotType Slot,
        string UserName,
        string UserDepartment
    );

    public static SlotAvailability ComputeDeskAvailability(
        Desk targetDesk,
        IEnumerable<Booking> deskBookingsOnDate,
        User caller) =>
        ComputeDeskAvailability(
            new DeskAvailabilityDescriptor(
                targetDesk.Id,
                targetDesk.AllocationType,
                targetDesk.DesignatedUserId,
                targetDesk.DesignatedUserName,
                targetDesk.DesignatedDepartment,
                targetDesk.RequiresApproval),
            deskBookingsOnDate
                .Where(b => IsActiveBooking(b.Status))
                .Select(b => new BookingSlotProjection(b.DeskId, b.Slot, b.UserName, b.UserDepartment)),
            caller);

    public static SlotAvailability ComputeDeskAvailability(
        DeskAvailabilityDescriptor targetDesk,
        IEnumerable<BookingSlotProjection> activeDeskBookings,
        User? caller)
    {
        var isDesignatedToOther = false;
        string? designatedUser = null;
        var requiresApproval = false;

        if (targetDesk.AllocationType == DeskAllocationType.Designated)
        {
            if (!string.IsNullOrWhiteSpace(targetDesk.DesignatedUserId) &&
                (caller is null || !string.Equals(targetDesk.DesignatedUserId, caller.Id, StringComparison.OrdinalIgnoreCase)))
            {
                isDesignatedToOther = true;
                designatedUser = targetDesk.DesignatedUserName;
            }
            else if (!string.IsNullOrWhiteSpace(targetDesk.DesignatedDepartment) &&
                     (caller is null || !string.Equals(targetDesk.DesignatedDepartment, caller.Department, StringComparison.OrdinalIgnoreCase)))
            {
                isDesignatedToOther = true;
                designatedUser = targetDesk.DesignatedDepartment;
            }
        }

        if (targetDesk.RequiresApproval == true || targetDesk.AllocationType == DeskAllocationType.RequiresApproval)
        {
            requiresApproval = true;
        }

        var morningAvail = true;
        var afternoonAvail = true;
        var fullDayAvail = true;

        BookedBySlotInfo? morningBy = null;
        BookedBySlotInfo? afternoonBy = null;
        BookedBySlotInfo? fullDayBy = null;

        foreach (var b in activeDeskBookings)
        {
            var slotInfo = new BookedBySlotInfo(b.UserName, b.UserDepartment);
            if (b.Slot == SlotType.FullDay)
            {
                morningAvail = false;
                afternoonAvail = false;
                fullDayAvail = false;
                fullDayBy = slotInfo;
                morningBy = slotInfo;
                afternoonBy = slotInfo;
            }
            else if (b.Slot == SlotType.Morning)
            {
                morningAvail = false;
                fullDayAvail = false;
                morningBy = slotInfo;
            }
            else if (b.Slot == SlotType.Afternoon)
            {
                afternoonAvail = false;
                fullDayAvail = false;
                afternoonBy = slotInfo;
            }
        }

        return new SlotAvailability(
            Morning: morningAvail,
            Afternoon: afternoonAvail,
            FullDay: fullDayAvail,
            IsDesignatedToOther: isDesignatedToOther,
            DesignatedUser: designatedUser,
            RequiresApproval: requiresApproval,
            BookedBy: new BookedBySlots(
                Morning: morningBy,
                Afternoon: afternoonBy,
                FullDay: fullDayBy
            )
        );
    }

    public static UserStats ComputeUserStats(
        IReadOnlyList<Booking> userBookings,
        string? referenceDate = null,
        string? month = null)
    {
        var todayUtc = GetTodayUtcDateString();
        var refDate = string.IsNullOrWhiteSpace(referenceDate) ? todayUtc : referenceDate.Trim();
        var monthPrefix = !string.IsNullOrWhiteSpace(month)
            ? month.Trim()
            : refDate.Length >= 7 ? refDate[..7] : todayUtc[..7];

        var completed = userBookings.Count(b =>
            b.Status == BookingStatus.CheckedIn ||
            (b.Status == BookingStatus.Confirmed && string.CompareOrdinal(b.Date, refDate) < 0));

        var upcoming = userBookings.Count(b =>
            b.Status == BookingStatus.Confirmed && string.CompareOrdinal(b.Date, refDate) >= 0);

        var cancelled = userBookings.Count(b => b.Status == BookingStatus.Cancelled);
        var pendingApprovals = userBookings.Count(b => b.Status == BookingStatus.PendingApproval);

        var total = userBookings.Count;
        var cancellationRate = total > 0 ? (int)Math.Round((double)cancelled / total * 100) : 0;

        var activeBookings = userBookings.Where(b => IsActiveBooking(b.Status)).ToList();

        MostCommonDeskStat? mostCommonDesk = activeBookings
            .GroupBy(b => b.DeskId)
            .Select(g => new MostCommonDeskStat(
                DeskCode: g.First().DeskCode,
                DeskName: g.First().DeskName,
                Count: g.Count()))
            .OrderByDescending(x => x.Count)
            .FirstOrDefault();

        var morningCount = activeBookings.Count(b => b.Slot == SlotType.Morning);
        var afternoonCount = activeBookings.Count(b => b.Slot == SlotType.Afternoon);
        var fullDayCount = activeBookings.Count(b => b.Slot == SlotType.FullDay);

        var preferredSlot = "balanced";
        if (fullDayCount > morningCount && fullDayCount > afternoonCount)
        {
            preferredSlot = "full_day";
        }
        else if (morningCount > fullDayCount && morningCount > afternoonCount)
        {
            preferredSlot = "morning";
        }
        else if (afternoonCount > fullDayCount && afternoonCount > morningCount)
        {
            preferredSlot = "afternoon";
        }

        var daysInOfficeThisMonth = activeBookings
            .Where(b => b.Status != BookingStatus.PendingApproval && b.Date.StartsWith(monthPrefix, StringComparison.Ordinal))
            .Select(b => b.Date)
            .Distinct(StringComparer.Ordinal)
            .Count();

        return new UserStats(
            TotalBookings: total,
            UpcomingCount: upcoming,
            CompletedCount: completed,
            CancelledCount: cancelled,
            PendingApprovalsCount: pendingApprovals,
            CancellationRate: cancellationRate,
            MostCommonDesk: mostCommonDesk,
            PreferredSlot: preferredSlot,
            DaysInOfficeThisMonth: daysInOfficeThisMonth
        );
    }
}

public static class DatabaseConfigurationExtensions
{
    public const int DefaultCommandTimeoutSeconds = 30;
    public const int DefaultDbContextPoolSize = 128;

    public static IServiceCollection AddDeskinationDatabase(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var providerSetting = configuration["Database:Provider"]?.Trim();
        if (!string.IsNullOrEmpty(providerSetting) &&
            !string.Equals(providerSetting, "PostgreSQL", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(providerSetting, "Postgres", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(providerSetting, "Npgsql", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"Unsupported Database:Provider '{providerSetting}'. Only PostgreSQL is supported.");
        }

        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "PostgreSQL connection string 'ConnectionStrings:DefaultConnection' is required.");
        }

        var configuredTimeout = configuration.GetValue<int?>("Database:CommandTimeoutSeconds");
        var commandTimeoutSeconds = configuredTimeout is > 0
            ? configuredTimeout.Value
            : DefaultCommandTimeoutSeconds;

        var configuredPoolSize = configuration.GetValue<int?>("Database:PoolSize");
        var poolSize = configuredPoolSize is > 0
            ? configuredPoolSize.Value
            : DefaultDbContextPoolSize;

        services.AddDbContextPool<DeskinationDbContext>(
            options => options.UseNpgsql(
                connectionString,
                npgsql =>
                {
                    npgsql.MigrationsAssembly(typeof(DeskinationDbContext).Assembly.GetName().Name);
                    npgsql.CommandTimeout(commandTimeoutSeconds);
                }),
            poolSize: poolSize);

        return services;
    }
}
