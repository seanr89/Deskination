using System.Globalization;
using System.Security.Claims;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Endpoints;

public static class WorkspaceEndpoints
{
    public static IEndpointRouteBuilder MapWorkspaceEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/workspace")
            .WithTags("Workspace")
            .RequireAuthorization(AuthPolicies.EmployeeOrAdmin);

        group.MapGet("/analytics", async (
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken,
            string? locationId = null,
            string? selectedDate = null,
            string? todayDate = null,
            int? advanceDays = null,
            string? userId = null) =>
        {
            var today = !string.IsNullOrWhiteSpace(todayDate) &&
                        BookingDomainRules.TryParseIsoDate(todayDate, out var parsedToday)
                ? parsedToday
                : BookingDomainRules.GetTodayUtcDate();

            if (!string.IsNullOrWhiteSpace(todayDate) &&
                !BookingDomainRules.TryParseIsoDate(todayDate, out _))
            {
                return Results.BadRequest(new { message = "todayDate must be a valid YYYY-MM-DD date." });
            }

            if (!string.IsNullOrWhiteSpace(selectedDate) &&
                !BookingDomainRules.TryParseIsoDate(selectedDate, out _))
            {
                return Results.BadRequest(new { message = "selectedDate must be a valid YYYY-MM-DD date." });
            }

            var selected = !string.IsNullOrWhiteSpace(selectedDate) &&
                           BookingDomainRules.TryParseIsoDate(selectedDate, out var parsedSelected)
                ? parsedSelected
                : today;

            var todayIso = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var tomorrowIso = today.AddDays(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var selectedIso = selected.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var effectiveAdvanceDays = Math.Clamp(advanceDays ?? 30, 1, 90);
            var rangeEnd = today.AddDays(effectiveAdvanceDays - 1);
            var rangeEndIso = rangeEnd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var availabilityByDate = new Dictionary<string, IReadOnlyDictionary<string, SlotAvailability>>(StringComparer.Ordinal);
            var occupancyByDate = new Dictionary<string, LocationOccupancyResponse>(StringComparer.Ordinal);
            var colleaguesByDate = new Dictionary<string, IReadOnlyList<Booking>>(StringComparer.Ordinal);
            UserStats? userStats = null;

            if (!string.IsNullOrWhiteSpace(locationId))
            {
                var loc = locationId.Trim();

                var desks = await db.Desks
                    .AsNoTracking()
                    .Where(d => d.LocationId == loc)
                    .Select(d => new
                    {
                        d.Status,
                        Descriptor = new BookingDomainRules.DeskAvailabilityDescriptor(
                            d.Id,
                            d.AllocationType,
                            d.DesignatedUserId,
                            d.DesignatedUserName,
                            d.DesignatedDepartment,
                            d.RequiresApproval)
                    })
                    .ToListAsync(cancellationToken);

                var activeDesksCount = desks.Count(d => d.Status == DeskStatus.Active);

                User? caller = null;
                if (desks.Any(d => d.Descriptor.AllocationType == DeskAllocationType.Designated))
                {
                    caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
                }

                // 1. Occupancy counts aggregated directly in SQL (at most one row per date, <= 91 rows).
                Dictionary<string, int> bookedCountByDate;
                if (activeDesksCount > 0)
                {
                    bookedCountByDate = await BookingAnalyticsQueries.GetBookedDeskCountsByDateAsync(
                        db,
                        loc,
                        todayIso,
                        rangeEndIso,
                        extraDateIso: selectedIso,
                        cancellationToken: cancellationToken);
                }
                else
                {
                    bookedCountByDate = new Dictionary<string, int>(StringComparer.Ordinal);
                }

                for (var d = today; d <= rangeEnd; d = d.AddDays(1))
                {
                    var iso = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    occupancyByDate[iso] = BuildOccupancyResponse(activeDesksCount, bookedCountByDate.GetValueOrDefault(iso, 0));
                }

                if (!occupancyByDate.ContainsKey(selectedIso))
                {
                    occupancyByDate[selectedIso] = BuildOccupancyResponse(activeDesksCount, bookedCountByDate.GetValueOrDefault(selectedIso, 0));
                }

                // 2. Active bookings only for the 1-2 colleague dates (todayIso, selectedIso).
                var colleagueDates = new[] { todayIso, selectedIso }
                    .Distinct(StringComparer.Ordinal)
                    .ToArray();

                var colleagueBookings = desks.Count > 0
                    ? await db.Bookings
                        .AsNoTracking()
                        .Where(b =>
                            b.LocationId == loc &&
                            colleagueDates.Contains(b.Date) &&
                            b.Status != BookingStatus.Cancelled &&
                            b.Status != BookingStatus.Rejected)
                        .ToListAsync(cancellationToken)
                    : [];

                var colleaguesGroupedByDate = colleagueBookings
                    .GroupBy(b => b.Date, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

                foreach (var targetDate in colleagueDates)
                {
                    colleaguesByDate[targetDate] = colleaguesGroupedByDate.TryGetValue(targetDate, out var listForDate)
                        ? listForDate
                        : [];
                }

                // 3. Lightweight 4-column projection for tomorrowIso availability only if not already fetched above.
                List<BookingDomainRules.BookingSlotProjection>? tomorrowSlots = null;
                var tomorrowAlreadyFetched = colleagueDates.Contains(tomorrowIso, StringComparer.Ordinal);
                if (desks.Count > 0 && !tomorrowAlreadyFetched)
                {
                    tomorrowSlots = await db.Bookings
                        .AsNoTracking()
                        .Where(b =>
                            b.LocationId == loc &&
                            b.Date == tomorrowIso &&
                            b.Status != BookingStatus.Cancelled &&
                            b.Status != BookingStatus.Rejected)
                        .Select(b => new BookingDomainRules.BookingSlotProjection(
                            b.DeskId,
                            b.Slot,
                            b.UserName,
                            b.UserDepartment))
                        .ToListAsync(cancellationToken);
                }

                var availabilityDates = new[] { selectedIso, todayIso, tomorrowIso }
                    .Distinct(StringComparer.Ordinal);

                foreach (var targetDate in availabilityDates)
                {
                    if (desks.Count == 0)
                    {
                        availabilityByDate[targetDate] = new Dictionary<string, SlotAvailability>(StringComparer.Ordinal);
                        continue;
                    }

                    IEnumerable<BookingDomainRules.BookingSlotProjection> dateSlots;
                    if (string.Equals(targetDate, tomorrowIso, StringComparison.Ordinal) && !tomorrowAlreadyFetched)
                    {
                        dateSlots = tomorrowSlots ?? [];
                    }
                    else if (colleaguesGroupedByDate.TryGetValue(targetDate, out var bookingsForDate))
                    {
                        dateSlots = bookingsForDate.Select(b => new BookingDomainRules.BookingSlotProjection(
                            b.DeskId,
                            b.Slot,
                            b.UserName,
                            b.UserDepartment));
                    }
                    else
                    {
                        dateSlots = [];
                    }

                    var slotsByDesk = dateSlots
                        .GroupBy(s => s.DeskId, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => (IEnumerable<BookingDomainRules.BookingSlotProjection>)g, StringComparer.Ordinal);

                    var deskAvailabilityMap = new Dictionary<string, SlotAvailability>(desks.Count, StringComparer.Ordinal);
                    foreach (var desk in desks)
                    {
                        var deskSlots = slotsByDesk.TryGetValue(desk.Descriptor.Id, out var slotList) ? slotList : [];
                        deskAvailabilityMap[desk.Descriptor.Id] = BookingDomainRules.ComputeDeskAvailability(
                            desk.Descriptor,
                            deskSlots,
                            caller);
                    }

                    availabilityByDate[targetDate] = deskAvailabilityMap;
                }
            }

            if (!string.IsNullOrWhiteSpace(userId))
            {
                var usr = userId.Trim();
                userStats = await BookingAnalyticsQueries.ComputeUserStatsAsync(
                    db,
                    usr,
                    todayIso,
                    todayIso[..7],
                    cancellationToken: cancellationToken);
            }

            return Results.Ok(new WorkspaceAnalyticsResponse(
                AvailabilityByDate: availabilityByDate,
                OccupancyByDate: occupancyByDate,
                ColleaguesByDate: colleaguesByDate,
                UserStats: userStats
            ));
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetWorkspaceAnalytics")
        .WithSummary("Computes batch desk availability, occupancy range, colleagues in office, and user stats in one request.");

        group.MapPost("/reset", async (
            DeskinationDbContext db,
            BootstrapOwnerOptions ownerOptions,
            CancellationToken cancellationToken) =>
        {
            var snapshot = await DeskinationSeeder.ResetToDefaultsAsync(db, ownerOptions, cancellationToken);
            return Results.Ok(snapshot);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("ResetWorkspaceToDefaults")
        .WithSummary("Resets DeskinationDbContext tables back to the canonical seed dataset.");

        return app;
    }

    private static LocationOccupancyResponse BuildOccupancyResponse(int activeDesksCount, int bookedDesks)
    {
        if (activeDesksCount == 0)
        {
            return new LocationOccupancyResponse(Total: 0, Booked: 0, Rate: 0);
        }

        var rate = (int)Math.Round((double)bookedDesks / activeDesksCount * 100);
        return new LocationOccupancyResponse(Total: activeDesksCount, Booked: bookedDesks, Rate: rate);
    }
}
