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
                var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);

                var desks = await db.Desks
                    .AsNoTracking()
                    .Where(d => d.LocationId == loc)
                    .ToListAsync(cancellationToken);

                var activeDesksCount = desks.Count(d => d.Status == DeskStatus.Active);

                var minDateIso = string.CompareOrdinal(selectedIso, todayIso) < 0 ? selectedIso : todayIso;
                var maxDateIso = string.CompareOrdinal(selectedIso, rangeEndIso) > 0 ? selectedIso : rangeEndIso;
                if (string.CompareOrdinal(tomorrowIso, maxDateIso) > 0)
                {
                    maxDateIso = tomorrowIso;
                }

                var locationBookings = desks.Count > 0
                    ? await db.Bookings
                        .AsNoTracking()
                        .Where(b =>
                            b.LocationId == loc &&
                            b.Date.CompareTo(minDateIso) >= 0 &&
                            b.Date.CompareTo(maxDateIso) <= 0)
                        .ToListAsync(cancellationToken)
                    : [];

                var bookingsByDate = locationBookings
                    .GroupBy(b => b.Date, StringComparer.Ordinal)
                    .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

                var availabilityDates = new[] { selectedIso, todayIso, tomorrowIso }
                    .Distinct(StringComparer.Ordinal);

                foreach (var targetDate in availabilityDates)
                {
                    if (desks.Count == 0)
                    {
                        availabilityByDate[targetDate] = new Dictionary<string, SlotAvailability>(StringComparer.Ordinal);
                        continue;
                    }

                    var dateBookings = bookingsByDate.TryGetValue(targetDate, out var listForDate)
                        ? listForDate
                        : [];

                    var bookingsByDesk = dateBookings
                        .GroupBy(b => b.DeskId, StringComparer.Ordinal)
                        .ToDictionary(g => g.Key, g => (IEnumerable<Booking>)g, StringComparer.Ordinal);

                    var deskAvailabilityMap = new Dictionary<string, SlotAvailability>(desks.Count, StringComparer.Ordinal);
                    foreach (var desk in desks)
                    {
                        var deskBookings = bookingsByDesk.TryGetValue(desk.Id, out var deskList) ? deskList : [];
                        deskAvailabilityMap[desk.Id] = BookingDomainRules.ComputeDeskAvailability(desk, deskBookings, caller);
                    }

                    availabilityByDate[targetDate] = deskAvailabilityMap;
                }

                for (var d = today; d <= rangeEnd; d = d.AddDays(1))
                {
                    var iso = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    occupancyByDate[iso] = ComputeOccupancyForDate(activeDesksCount, bookingsByDate, iso);
                }

                if (!occupancyByDate.ContainsKey(selectedIso))
                {
                    occupancyByDate[selectedIso] = ComputeOccupancyForDate(activeDesksCount, bookingsByDate, selectedIso);
                }

                var colleagueDates = new[] { todayIso, selectedIso }
                    .Distinct(StringComparer.Ordinal);

                foreach (var targetDate in colleagueDates)
                {
                    var activeColleagues = bookingsByDate.TryGetValue(targetDate, out var listForDate)
                        ? listForDate.Where(b => BookingDomainRules.IsActiveBooking(b.Status)).ToList()
                        : [];
                    colleaguesByDate[targetDate] = activeColleagues;
                }
            }

            if (!string.IsNullOrWhiteSpace(userId))
            {
                var usr = userId.Trim();
                var userBookings = await db.Bookings
                    .AsNoTracking()
                    .Where(b => b.UserId == usr)
                    .ToListAsync(cancellationToken);

                userStats = BookingDomainRules.ComputeUserStats(
                    userBookings,
                    todayIso,
                    todayIso[..7]);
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

    private static LocationOccupancyResponse ComputeOccupancyForDate(
        int activeDesksCount,
        IReadOnlyDictionary<string, List<Booking>> bookingsByDate,
        string isoDate)
    {
        if (activeDesksCount == 0)
        {
            return new LocationOccupancyResponse(Total: 0, Booked: 0, Rate: 0);
        }

        if (!bookingsByDate.TryGetValue(isoDate, out var listForDate) || listForDate.Count == 0)
        {
            return new LocationOccupancyResponse(Total: activeDesksCount, Booked: 0, Rate: 0);
        }

        var bookedDesks = listForDate
            .Where(b => BookingDomainRules.IsActiveBooking(b.Status))
            .Select(b => b.DeskId)
            .Distinct(StringComparer.Ordinal)
            .Count();

        var rate = (int)Math.Round((double)bookedDesks / activeDesksCount * 100);
        return new LocationOccupancyResponse(Total: activeDesksCount, Booked: bookedDesks, Rate: rate);
    }
}
