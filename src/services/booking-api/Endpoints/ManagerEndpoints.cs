using System.Security.Claims;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Endpoints;

public static class ManagerEndpoints
{
    private const int MaxBookingsDateRangeDays = 62;

    public static IEndpointRouteBuilder MapManagerEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/manager")
            .WithTags("Manager")
            .RequireAuthorization(AuthPolicies.ManagerOrAdmin);

        group.MapGet("/team", async (
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            HttpResponse response,
            CancellationToken cancellationToken,
            string? date = null,
            string? search = null,
            string? locationId = null,
            string? status = null,
            string? managerId = null,
            int? limit = null,
            int? offset = null) =>
        {
            if (!PaginationHelper.TryValidateLimitAndOffset(
                    limit,
                    offset,
                    PaginationHelper.DefaultUsersLimit,
                    out var effectiveLimit,
                    out var effectiveOffset,
                    out var paginationError))
            {
                return paginationError!;
            }

            var targetDate = string.IsNullOrWhiteSpace(date)
                ? BookingDomainRules.GetTodayUtcDateString()
                : date.Trim();

            if (!BookingDomainRules.TryParseIsoDate(targetDate, out _))
            {
                return Results.BadRequest(new { message = "date must be a valid YYYY-MM-DD date." });
            }

            string? normalizedStatus = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                normalizedStatus = status.Trim().ToLowerInvariant();
                if (normalizedStatus is not ("in_office" or "pending_approval" or "remote"))
                {
                    return Results.BadRequest(new
                    {
                        message = $"Invalid status '{status}'. Expected 'in_office', 'pending_approval', or 'remote'."
                    });
                }
            }

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            var isAdmin = caller.Role.HasAdminPrivileges();

            IQueryable<User> usersQuery = db.Users.AsNoTracking();

            var requestedManagerId = string.IsNullOrWhiteSpace(managerId) ? null : managerId.Trim();
            if (!isAdmin)
            {
                if (requestedManagerId is not null &&
                    !string.Equals(requestedManagerId, "me", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(requestedManagerId, caller.Id, StringComparison.Ordinal))
                {
                    return Results.Json(
                        new { message = "Managers can only view their own direct reports." },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                usersQuery = usersQuery.Where(u => u.ManagerId == caller.Id);
            }
            else if (requestedManagerId is not null &&
                     !string.Equals(requestedManagerId, "all", StringComparison.OrdinalIgnoreCase))
            {
                var targetManagerId = string.Equals(requestedManagerId, "me", StringComparison.OrdinalIgnoreCase)
                    ? caller.Id
                    : requestedManagerId;
                usersQuery = usersQuery.Where(u => u.ManagerId == targetManagerId);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var termTrimmed = search.Trim();
                if (db.Database.IsNpgsql())
                {
                    var pattern = SearchQueryHelper.BuildContainsLikePattern(termTrimmed);
                    usersQuery = usersQuery.Where(u =>
                        EF.Functions.ILike(u.Name, pattern) ||
                        EF.Functions.ILike(u.Email, pattern) ||
                        EF.Functions.ILike(u.Department, pattern) ||
                        EF.Functions.ILike(u.JobTitle, pattern));
                }
                else
                {
                    var termLower = termTrimmed.ToLowerInvariant();
                    usersQuery = usersQuery.Where(u =>
                        u.Name.ToLower().Contains(termLower) ||
                        u.Email.ToLower().Contains(termLower) ||
                        u.Department.ToLower().Contains(termLower) ||
                        u.JobTitle.ToLower().Contains(termLower));
                }
            }

            var targetLocationId = string.IsNullOrWhiteSpace(locationId) ? null : locationId.Trim();
            IQueryable<Booking> activeDateBookingsQuery = db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.Date == targetDate &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected);

            if (targetLocationId is not null)
            {
                activeDateBookingsQuery = activeDateBookingsQuery.Where(b => b.LocationId == targetLocationId);
            }

            if (normalizedStatus == "in_office")
            {
                usersQuery = usersQuery.Where(u =>
                    activeDateBookingsQuery.Any(b =>
                        b.UserId == u.Id &&
                        (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.CheckedIn)));
            }
            else if (normalizedStatus == "pending_approval")
            {
                usersQuery = usersQuery.Where(u =>
                    !activeDateBookingsQuery.Any(b =>
                        b.UserId == u.Id &&
                        (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.CheckedIn)) &&
                    activeDateBookingsQuery.Any(b =>
                        b.UserId == u.Id &&
                        b.Status == BookingStatus.PendingApproval));
            }
            else if (normalizedStatus == "remote")
            {
                usersQuery = usersQuery.Where(u =>
                    !activeDateBookingsQuery.Any(b => b.UserId == u.Id));
            }

            var totalCount = await usersQuery.CountAsync(cancellationToken);

            usersQuery = usersQuery
                .OrderBy(u => u.Name)
                .ThenBy(u => u.Id);

            if (effectiveOffset > 0)
            {
                usersQuery = usersQuery.Skip(effectiveOffset);
            }

            var rows = await usersQuery
                .Take(effectiveLimit + 1)
                .ToListAsync(cancellationToken);

            var hasMore = rows.Count > effectiveLimit;
            var pageUsers = hasMore ? rows.GetRange(0, effectiveLimit) : rows;
            var pageUserIds = pageUsers.Select(u => u.Id).ToArray();

            var bookingsForPage = pageUserIds.Length > 0
                ? await activeDateBookingsQuery
                    .Where(b => pageUserIds.Contains(b.UserId))
                    .OrderBy(b => b.Slot)
                    .ThenBy(b => b.DeskCode)
                    .Select(b => new
                    {
                        b.UserId,
                        Preview = new TeamMemberBookingPreviewDto(
                            b.Id,
                            b.DeskId,
                            b.DeskCode,
                            b.DeskName,
                            b.LocationId,
                            b.LocationName,
                            b.FloorId,
                            b.FloorName,
                            b.Date,
                            b.Slot,
                            b.Status)
                    })
                    .ToListAsync(cancellationToken)
                : [];

            var bookingsByUser = bookingsForPage.ToLookup(x => x.UserId, x => x.Preview);

            var items = pageUsers
                .Select(u =>
                {
                    var memberBookings = bookingsByUser[u.Id].ToArray();
                    var attendanceStatus = memberBookings.Any(b =>
                            b.Status is BookingStatus.Confirmed or BookingStatus.CheckedIn)
                        ? "in_office"
                        : memberBookings.Any(b => b.Status == BookingStatus.PendingApproval)
                        ? "pending_approval"
                        : "remote";

                    return new TeamMemberSummaryDto(
                        Id: u.Id,
                        Name: u.Name,
                        Email: u.Email,
                        Role: u.Role,
                        Department: u.Department,
                        JobTitle: u.JobTitle,
                        AvatarColor: u.AvatarColor,
                        ManagerId: u.ManagerId,
                        TodayBookings: memberBookings,
                        AttendanceStatus: attendanceStatus);
                })
                .ToList();

            PaginationHelper.ApplyPaginationHeaders(response, totalCount, hasMore);
            return Results.Ok(items);
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetManagerTeam")
        .WithSummary("Returns paginated team members with direct-report email visibility and attendance status for the target date.");

        group.MapGet("/team/bookings", async (
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            HttpResponse response,
            CancellationToken cancellationToken,
            string? from = null,
            string? to = null,
            string? locationId = null,
            string? userId = null,
            string? managerId = null,
            int? limit = null,
            int? offset = null) =>
        {
            if (!PaginationHelper.TryValidateLimitAndOffset(
                    limit,
                    offset,
                    PaginationHelper.DefaultBookingsLimit,
                    out var effectiveLimit,
                    out var effectiveOffset,
                    out var paginationError))
            {
                return paginationError!;
            }

            var fromStr = string.IsNullOrWhiteSpace(from)
                ? BookingDomainRules.GetTodayUtcDateString()
                : from.Trim();

            if (!BookingDomainRules.TryParseIsoDate(fromStr, out var fromDate))
            {
                return Results.BadRequest(new { message = "from must be a valid YYYY-MM-DD date." });
            }

            var toStr = string.IsNullOrWhiteSpace(to)
                ? fromDate.AddDays(6).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
                : to.Trim();

            if (!BookingDomainRules.TryParseIsoDate(toStr, out var toDate))
            {
                return Results.BadRequest(new { message = "to must be a valid YYYY-MM-DD date." });
            }

            if (toDate < fromDate)
            {
                return Results.BadRequest(new { message = "to must be on or after from." });
            }

            if (toDate.DayNumber - fromDate.DayNumber > MaxBookingsDateRangeDays)
            {
                return Results.BadRequest(new
                {
                    message = $"Date range cannot exceed {MaxBookingsDateRangeDays} days."
                });
            }

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            var isAdmin = caller.Role.HasAdminPrivileges();

            IQueryable<User> scopedUsersQuery = db.Users.AsNoTracking();
            var requestedManagerId = string.IsNullOrWhiteSpace(managerId) ? null : managerId.Trim();

            if (!isAdmin)
            {
                if (requestedManagerId is not null &&
                    !string.Equals(requestedManagerId, "me", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(requestedManagerId, caller.Id, StringComparison.Ordinal))
                {
                    return Results.Json(
                        new { message = "Managers can only view bookings for their own direct reports." },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                scopedUsersQuery = scopedUsersQuery.Where(u => u.ManagerId == caller.Id);
            }
            else if (requestedManagerId is not null &&
                     !string.Equals(requestedManagerId, "all", StringComparison.OrdinalIgnoreCase))
            {
                var targetManagerId = string.Equals(requestedManagerId, "me", StringComparison.OrdinalIgnoreCase)
                    ? caller.Id
                    : requestedManagerId;
                scopedUsersQuery = scopedUsersQuery.Where(u => u.ManagerId == targetManagerId);
            }

            if (!string.IsNullOrWhiteSpace(userId))
            {
                var targetUserId = userId.Trim();
                if (!isAdmin)
                {
                    var isDirectReport = await scopedUsersQuery
                        .AnyAsync(u => u.Id == targetUserId, cancellationToken);

                    if (!isDirectReport)
                    {
                        return Results.Json(
                            new { message = "You can only view bookings for users on your team." },
                            statusCode: StatusCodes.Status403Forbidden);
                    }
                }

                scopedUsersQuery = scopedUsersQuery.Where(u => u.Id == targetUserId);
            }

            var scopedUserIdsQuery = scopedUsersQuery.Select(u => u.Id);

            IQueryable<Booking> bookingsQuery = db.Bookings
                .AsNoTracking()
                .Where(b =>
                    scopedUserIdsQuery.Contains(b.UserId) &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected &&
                    string.Compare(b.Date, fromStr) >= 0 &&
                    string.Compare(b.Date, toStr) <= 0);

            if (!string.IsNullOrWhiteSpace(locationId))
            {
                var targetLocationId = locationId.Trim();
                bookingsQuery = bookingsQuery.Where(b => b.LocationId == targetLocationId);
            }

            var totalCount = await bookingsQuery.CountAsync(cancellationToken);

            bookingsQuery = bookingsQuery
                .OrderBy(b => b.Date)
                .ThenBy(b => b.UserName)
                .ThenBy(b => b.Slot)
                .ThenBy(b => b.Id);

            if (effectiveOffset > 0)
            {
                bookingsQuery = bookingsQuery.Skip(effectiveOffset);
            }

            var rows = await bookingsQuery
                .Select(b => new TeamBookingItemDto(
                    b.Id,
                    b.DeskId,
                    b.DeskCode,
                    b.DeskName,
                    b.LocationId,
                    b.LocationName,
                    b.FloorId,
                    b.FloorName,
                    b.UserId,
                    b.UserName,
                    b.UserDepartment,
                    b.Date,
                    b.Slot,
                    b.Status,
                    b.CreatedAt))
                .Take(effectiveLimit + 1)
                .ToListAsync(cancellationToken);

            var hasMore = rows.Count > effectiveLimit;
            var items = hasMore ? rows.GetRange(0, effectiveLimit) : rows;

            PaginationHelper.ApplyPaginationHeaders(response, totalCount, hasMore);
            return Results.Ok(items);
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetManagerTeamBookings")
        .WithSummary("Returns bounded active bookings for the manager's direct reports within the specified date range.");

        return app;
    }
}
