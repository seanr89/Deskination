using BookingApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Data;

public static class BookingAnalyticsQueries
{
    public sealed class DateBookedCountRow
    {
        public string Date { get; init; } = string.Empty;
        public int BookedCount { get; init; }
    }

    public sealed class UserStatsSummaryRow
    {
        public int Total { get; init; }
        public int Completed { get; init; }
        public int Upcoming { get; init; }
        public int Cancelled { get; init; }
        public int PendingApprovals { get; init; }
        public int MorningActive { get; init; }
        public int AfternoonActive { get; init; }
        public int FullDayActive { get; init; }
    }

    public sealed class MostCommonDeskRow
    {
        public string DeskId { get; init; } = string.Empty;
        public string DeskCode { get; init; } = string.Empty;
        public string DeskName { get; init; } = string.Empty;
        public int Count { get; init; }
    }

    public static IQueryable<DateBookedCountRow> BuildOccupancyRangeQuery(
        DeskinationDbContext db,
        string locationId,
        string startDateIso,
        string endDateIso,
        string? extraDateIso = null)
    {
        var includeExtraDate =
            !string.IsNullOrWhiteSpace(extraDateIso) &&
            (string.CompareOrdinal(extraDateIso, startDateIso) < 0 ||
             string.CompareOrdinal(extraDateIso, endDateIso) > 0);

        IQueryable<Booking> filtered = db.Bookings
            .AsNoTracking()
            .Where(b =>
                b.LocationId == locationId &&
                b.Status != BookingStatus.Cancelled &&
                b.Status != BookingStatus.Rejected);

        filtered = includeExtraDate
            ? filtered.Where(b =>
                (string.Compare(b.Date, startDateIso) >= 0 && string.Compare(b.Date, endDateIso) <= 0) ||
                b.Date == extraDateIso)
            : filtered.Where(b =>
                string.Compare(b.Date, startDateIso) >= 0 &&
                string.Compare(b.Date, endDateIso) <= 0);

        return filtered
            .GroupBy(b => b.Date)
            .Select(g => new DateBookedCountRow
            {
                Date = g.Key,
                BookedCount = g.Select(b => b.DeskId).Distinct().Count()
            });
    }

    public static async Task<Dictionary<string, int>> GetBookedDeskCountsByDateAsync(
        DeskinationDbContext db,
        string locationId,
        string startDateIso,
        string endDateIso,
        string? extraDateIso = null,
        CancellationToken cancellationToken = default)
    {
        var rows = await BuildOccupancyRangeQuery(db, locationId, startDateIso, endDateIso, extraDateIso)
            .ToListAsync(cancellationToken);

        var result = new Dictionary<string, int>(rows.Count, StringComparer.Ordinal);
        foreach (var row in rows)
        {
            result[row.Date] = row.BookedCount;
        }

        return result;
    }

    public static IQueryable<UserStatsSummaryRow> BuildUserStatsSummaryQuery(
        IQueryable<Booking> userQuery,
        string refDate) =>
        userQuery
            .GroupBy(_ => 1)
            .Select(g => new UserStatsSummaryRow
            {
                Total = g.Count(),
                Completed = g.Count(b =>
                    b.Status == BookingStatus.CheckedIn ||
                    (b.Status == BookingStatus.Confirmed && string.Compare(b.Date, refDate) < 0)),
                Upcoming = g.Count(b =>
                    b.Status == BookingStatus.Confirmed && string.Compare(b.Date, refDate) >= 0),
                Cancelled = g.Count(b => b.Status == BookingStatus.Cancelled),
                PendingApprovals = g.Count(b => b.Status == BookingStatus.PendingApproval),
                MorningActive = g.Count(b =>
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected &&
                    b.Slot == SlotType.Morning),
                AfternoonActive = g.Count(b =>
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected &&
                    b.Slot == SlotType.Afternoon),
                FullDayActive = g.Count(b =>
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected &&
                    b.Slot == SlotType.FullDay)
            });

    public static IQueryable<MostCommonDeskRow> BuildMostCommonDeskQuery(IQueryable<Booking> userQuery) =>
        userQuery
            .Where(b => b.Status != BookingStatus.Cancelled && b.Status != BookingStatus.Rejected)
            .GroupBy(b => b.DeskId)
            .Select(g => new MostCommonDeskRow
            {
                DeskId = g.Key,
                DeskCode = g.Max(b => b.DeskCode)!,
                DeskName = g.Max(b => b.DeskName)!,
                Count = g.Count()
            })
            .OrderByDescending(x => x.Count)
            .ThenBy(x => x.DeskId);

    public static async Task<UserStats> ComputeUserStatsAsync(
        DeskinationDbContext db,
        string userId,
        string? referenceDate = null,
        string? month = null,
        string? sinceDate = null,
        CancellationToken cancellationToken = default)
    {
        var todayUtc = BookingDomainRules.GetTodayUtcDateString();
        var refDate = string.IsNullOrWhiteSpace(referenceDate) ? todayUtc : referenceDate.Trim();
        var monthPrefix = !string.IsNullOrWhiteSpace(month)
            ? month.Trim()
            : refDate.Length >= 7 ? refDate[..7] : todayUtc[..7];
        var normalizedSinceDate = string.IsNullOrWhiteSpace(sinceDate) ? null : sinceDate.Trim();

        IQueryable<Booking> userQuery = db.Bookings
            .AsNoTracking()
            .Where(b => b.UserId == userId);

        if (normalizedSinceDate is not null)
        {
            userQuery = userQuery.Where(b => string.Compare(b.Date, normalizedSinceDate) >= 0);
        }

        var summary = await BuildUserStatsSummaryQuery(userQuery, refDate)
            .FirstOrDefaultAsync(cancellationToken);

        if (summary is null || summary.Total == 0)
        {
            return new UserStats(
                TotalBookings: 0,
                UpcomingCount: 0,
                CompletedCount: 0,
                CancelledCount: 0,
                PendingApprovalsCount: 0,
                CancellationRate: 0,
                MostCommonDesk: null,
                PreferredSlot: "balanced",
                DaysInOfficeThisMonth: 0
            );
        }

        var cancellationRate = (int)Math.Round((double)summary.Cancelled / summary.Total * 100);

        var preferredSlot = "balanced";
        if (summary.FullDayActive > summary.MorningActive && summary.FullDayActive > summary.AfternoonActive)
        {
            preferredSlot = "full_day";
        }
        else if (summary.MorningActive > summary.FullDayActive && summary.MorningActive > summary.AfternoonActive)
        {
            preferredSlot = "morning";
        }
        else if (summary.AfternoonActive > summary.FullDayActive && summary.AfternoonActive > summary.MorningActive)
        {
            preferredSlot = "afternoon";
        }

        var activeCount = summary.MorningActive + summary.AfternoonActive + summary.FullDayActive;
        if (activeCount == 0)
        {
            return new UserStats(
                TotalBookings: summary.Total,
                UpcomingCount: summary.Upcoming,
                CompletedCount: summary.Completed,
                CancelledCount: summary.Cancelled,
                PendingApprovalsCount: summary.PendingApprovals,
                CancellationRate: cancellationRate,
                MostCommonDesk: null,
                PreferredSlot: preferredSlot,
                DaysInOfficeThisMonth: 0
            );
        }

        var topDesk = await BuildMostCommonDeskQuery(userQuery)
            .FirstOrDefaultAsync(cancellationToken);

        MostCommonDeskStat? mostCommonDesk = topDesk is not null
            ? new MostCommonDeskStat(topDesk.DeskCode, topDesk.DeskName, topDesk.Count)
            : null;

        var daysInOfficeThisMonth = await userQuery
            .Where(b =>
                (b.Status == BookingStatus.Confirmed || b.Status == BookingStatus.CheckedIn) &&
                b.Date.StartsWith(monthPrefix))
            .Select(b => b.Date)
            .Distinct()
            .CountAsync(cancellationToken);

        return new UserStats(
            TotalBookings: summary.Total,
            UpcomingCount: summary.Upcoming,
            CompletedCount: summary.Completed,
            CancelledCount: summary.Cancelled,
            PendingApprovalsCount: summary.PendingApprovals,
            CancellationRate: cancellationRate,
            MostCommonDesk: mostCommonDesk,
            PreferredSlot: preferredSlot,
            DaysInOfficeThisMonth: daysInOfficeThisMonth
        );
    }
}
