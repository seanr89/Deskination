using System.Text.Json.Serialization;

namespace BookingApi.Models;

[JsonConverter(typeof(JsonStringEnumConverter<Role>))]
public enum Role
{
    [JsonStringEnumMemberName("employee")] Employee,
    [JsonStringEnumMemberName("manager")] Manager,
    [JsonStringEnumMemberName("admin")] Admin,
    [JsonStringEnumMemberName("owner")] Owner
}

public static class RoleExtensions
{
    public static bool HasManagerPrivileges(this Role role) =>
        role is Role.Manager or Role.Admin or Role.Owner;

    public static bool HasAdminPrivileges(this Role role) =>
        role is Role.Admin or Role.Owner;

    public static Role MaxRole(Role first, Role second) =>
        (Role)Math.Max((int)first, (int)second);
}

[JsonConverter(typeof(JsonStringEnumConverter<SlotType>))]
public enum SlotType
{
    [JsonStringEnumMemberName("morning")] Morning,
    [JsonStringEnumMemberName("afternoon")] Afternoon,
    [JsonStringEnumMemberName("full_day")] FullDay
}

[JsonConverter(typeof(JsonStringEnumConverter<DeskType>))]
public enum DeskType
{
    [JsonStringEnumMemberName("standing")] Standing,
    [JsonStringEnumMemberName("standard")] Standard,
    [JsonStringEnumMemberName("dual_screen")] DualScreen,
    [JsonStringEnumMemberName("ultrawide")] Ultrawide,
    [JsonStringEnumMemberName("quiet_booth")] QuietBooth,
    [JsonStringEnumMemberName("window_view")] WindowView
}

[JsonConverter(typeof(JsonStringEnumConverter<DeskAllocationType>))]
public enum DeskAllocationType
{
    [JsonStringEnumMemberName("unreserved")] Unreserved,
    [JsonStringEnumMemberName("designated")] Designated,
    [JsonStringEnumMemberName("requires_approval")] RequiresApproval
}

[JsonConverter(typeof(JsonStringEnumConverter<DeskStatus>))]
public enum DeskStatus
{
    [JsonStringEnumMemberName("active")] Active,
    [JsonStringEnumMemberName("maintenance")] Maintenance
}

[JsonConverter(typeof(JsonStringEnumConverter<FloorElementType>))]
public enum FloorElementType
{
    [JsonStringEnumMemberName("room")] Room,
    [JsonStringEnumMemberName("entrance")] Entrance,
    [JsonStringEnumMemberName("kitchen")] Kitchen,
    [JsonStringEnumMemberName("restroom")] Restroom,
    [JsonStringEnumMemberName("stairs")] Stairs,
    [JsonStringEnumMemberName("window")] Window,
    [JsonStringEnumMemberName("wall")] Wall,
    [JsonStringEnumMemberName("zone_label")] ZoneLabel
}

[JsonConverter(typeof(JsonStringEnumConverter<BookingStatus>))]
public enum BookingStatus
{
    [JsonStringEnumMemberName("confirmed")] Confirmed,
    [JsonStringEnumMemberName("cancelled")] Cancelled,
    [JsonStringEnumMemberName("checked_in")] CheckedIn,
    [JsonStringEnumMemberName("pending_approval")] PendingApproval,
    [JsonStringEnumMemberName("rejected")] Rejected
}

public sealed record User(
    string Id,
    string Name,
    string Email,
    Role Role,
    string Department,
    string JobTitle,
    string AvatarColor,
    string? ManagerId = null
);

public sealed record DeskPosition(double X, double Y);

public sealed record Desk(
    string Id,
    string Code,
    string Name,
    string LocationId,
    string FloorId,
    string ZoneId,
    DeskType DeskType,
    DeskAllocationType? AllocationType,
    string? DesignatedUserId,
    string? DesignatedUserName,
    string? DesignatedDepartment,
    bool? RequiresApproval,
    IReadOnlyList<string> Equipment,
    DeskStatus Status,
    DeskPosition Position,
    int? Rotation = null,
    string? Notes = null
);

public sealed record Zone(
    string Id,
    string FloorId,
    string Name,
    string Code,
    string Description
);

public sealed record FloorElement(
    string Id,
    string Name,
    FloorElementType Type,
    double X,
    double Y,
    double Width,
    double Height,
    string? Label = null
);

public sealed record Floor(
    string Id,
    string LocationId,
    string Name,
    int Level,
    IReadOnlyList<Zone> Zones,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<FloorElement>? Elements = null
);

public sealed record Location(
    string Id,
    string Name,
    string City,
    string Country,
    string Address,
    string Timezone,
    IReadOnlyList<Floor> Floors,
    int AdvanceBookingDaysLimit,
    string OpeningHours,
    string Description
);

public sealed record Booking(
    string Id,
    string DeskId,
    string DeskCode,
    string DeskName,
    string LocationId,
    string LocationName,
    string FloorId,
    string FloorName,
    string UserId,
    string UserName,
    string UserEmail,
    string UserDepartment,
    string Date,
    SlotType Slot,
    BookingStatus Status,
    string CreatedAt,
    string? CancelledAt = null,
    string? CheckInAt = null,
    string? Notes = null,
    string? ApprovalReason = null,
    string? ReviewedBy = null,
    string? ReviewedAt = null,
    string? ReviewNotes = null
);

public sealed record ColleaguePresenceDto(
    string Id,
    string UserId,
    string UserName,
    string UserDepartment,
    string DeskId,
    string DeskCode,
    string FloorId,
    SlotType Slot,
    BookingStatus Status
);

public sealed record BookingListItemDto(
    string Id,
    string DeskId,
    string DeskCode,
    string DeskName,
    string LocationId,
    string LocationName,
    string FloorId,
    string FloorName,
    string UserId,
    string UserName,
    string UserDepartment,
    string Date,
    SlotType Slot,
    BookingStatus Status,
    string CreatedAt
);

public sealed record UserDirectoryItemDto(
    string Id,
    string Name,
    Role Role,
    string Department,
    string JobTitle,
    string AvatarColor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Email = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ManagerId = null
);

public sealed record TeamMemberBookingPreviewDto(
    string Id,
    string DeskId,
    string DeskCode,
    string DeskName,
    string LocationId,
    string LocationName,
    string FloorId,
    string FloorName,
    string Date,
    SlotType Slot,
    BookingStatus Status
);

public sealed record TeamMemberSummaryDto(
    string Id,
    string Name,
    string Email,
    Role Role,
    string Department,
    string JobTitle,
    string AvatarColor,
    string? ManagerId,
    IReadOnlyList<TeamMemberBookingPreviewDto> TodayBookings,
    string AttendanceStatus
);

public sealed record TeamBookingItemDto(
    string Id,
    string DeskId,
    string DeskCode,
    string DeskName,
    string LocationId,
    string LocationName,
    string FloorId,
    string FloorName,
    string UserId,
    string UserName,
    string UserDepartment,
    string Date,
    SlotType Slot,
    BookingStatus Status,
    string CreatedAt
);

public sealed record BookedBySlotInfo(
    string UserName,
    string Department
);

public sealed record BookedBySlots(
    [property: JsonPropertyName("morning"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    BookedBySlotInfo? Morning = null,
    [property: JsonPropertyName("afternoon"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    BookedBySlotInfo? Afternoon = null,
    [property: JsonPropertyName("full_day"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    BookedBySlotInfo? FullDay = null
);

public sealed record SlotAvailability(
    bool Morning,
    bool Afternoon,
    [property: JsonPropertyName("full_day")] bool FullDay,
    bool? IsDesignatedToOther = null,
    string? DesignatedUser = null,
    bool? RequiresApproval = null,
    BookedBySlots? BookedBy = null
);

public sealed record MostCommonDeskStat(
    string DeskCode,
    string DeskName,
    int Count
);

public sealed record UserStats(
    int TotalBookings,
    int UpcomingCount,
    int CompletedCount,
    int CancelledCount,
    int PendingApprovalsCount,
    int CancellationRate,
    MostCommonDeskStat? MostCommonDesk,
    string PreferredSlot,
    int DaysInOfficeThisMonth
);

public sealed record LocationOccupancyResponse(
    int Total,
    int Booked,
    int Rate
);

public sealed record DailyOccupancyReportRow(
    string Date,
    string LocationId,
    string LocationName,
    string City,
    string Country,
    int TotalDesks,
    int BookedDesksCount,
    int OccupancyRate,
    int MorningCount,
    int AfternoonCount,
    int FullDayCount,
    int CheckedInCount,
    int UniqueAttendeesCount,
    string AttendeeNames,
    string AttendeeDepartments,
    int CancellationsCount
);

public sealed record DailyOccupancyReportResponse(
    IReadOnlyList<DailyOccupancyReportRow> Rows,
    int AvgOccupancy,
    int TotalBookings,
    int UniqueEmployees,
    int TotalCancellations
);

// --- Request & Response DTOs ---

public sealed record UpsertUserRequest(
    string Name,
    string Email,
    string? Department = null,
    string? JobTitle = null,
    string? AvatarColor = null,
    string? Id = null,
    Role? Role = null
);

public sealed record CreateUserRequest(
    string? Id,
    string Name,
    string Email,
    Role? Role = null,
    string? Department = null,
    string? JobTitle = null,
    string? AvatarColor = null,
    string? ManagerId = null
);

public sealed record UpdateUserManagerRequest(
    string? ManagerId = null
);

public sealed record CreateLocationRequest(
    string Name,
    string City,
    string Country,
    string Address,
    string? Timezone = null,
    int? AdvanceBookingDaysLimit = null,
    string? OpeningHours = null,
    string? Description = null,
    IReadOnlyList<Floor>? Floors = null,
    string? Id = null
);

public sealed record UpdateFloorElementsRequest(
    IReadOnlyList<FloorElement> Elements
);

public sealed record CreateDeskRequest(
    string Code,
    string Name,
    string LocationId,
    string FloorId,
    string ZoneId,
    DeskType DeskType,
    DeskAllocationType? AllocationType,
    string? DesignatedUserId,
    string? DesignatedUserName,
    string? DesignatedDepartment,
    bool? RequiresApproval,
    IReadOnlyList<string>? Equipment,
    DeskStatus? Status,
    DeskPosition Position,
    int? Rotation = null,
    string? Notes = null,
    string? Id = null
);

public sealed record UpdateDeskAllocationRequest(
    DeskAllocationType AllocationType,
    string? DesignatedUserId = null,
    string? DesignatedUserName = null,
    string? DesignatedDepartment = null,
    bool? RequiresApproval = null
);

public sealed record UpdateDeskPositionRequest(
    DeskPosition Position,
    int? Rotation = null
);

public sealed record DeskPositionUpdateItem(
    string Id,
    DeskPosition Position,
    int? Rotation = null
);

public sealed record BatchUpdateDeskPositionsRequest(
    IReadOnlyList<DeskPositionUpdateItem> Updates
);

public sealed record CreateBookingRequest(
    string DeskId,
    string Date,
    SlotType Slot,
    string? Notes = null,
    string? ApprovalReason = null,
    bool? IsApprovalRequest = null
);

public sealed record BookingActionResponse(
    bool Success,
    string Message,
    Booking? Booking = null
);

public sealed record UpdateBookingRequest(
    SlotType? Slot = null,
    string? Notes = null
);

public sealed record CancelBookingRequest(
    string? Reason = null
);

public sealed record ApproveBookingRequest(
    string? Note = null
);

public sealed record RejectBookingRequest(
    string Reason
);

public sealed record WorkspaceSnapshotResponse(
    IReadOnlyList<User> Users,
    IReadOnlyList<Location> Locations,
    IReadOnlyList<Desk> Desks,
    IReadOnlyList<Booking> Bookings
);

public sealed record WorkspaceAnalyticsResponse(
    IReadOnlyDictionary<string, IReadOnlyDictionary<string, SlotAvailability>> AvailabilityByDate,
    IReadOnlyDictionary<string, LocationOccupancyResponse> OccupancyByDate,
    IReadOnlyDictionary<string, IReadOnlyList<ColleaguePresenceDto>> ColleaguesByDate,
    UserStats? UserStats = null
);


