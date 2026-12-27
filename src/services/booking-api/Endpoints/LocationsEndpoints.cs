using System.Globalization;
using System.Text;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Endpoints;

public static class LocationsEndpoints
{
    public static IEndpointRouteBuilder MapLocationsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/locations")
            .WithTags("Locations")
            .RequireAuthorization(AuthPolicies.EmployeeOrAdmin);

        group.MapGet("/", async (
            HttpRequest request,
            HttpResponse response,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            var locations = await db.Locations
                .AsNoTracking()
                .OrderBy(l => l.Id)
                .ToListAsync(cancellationToken);
            return HttpCachingHelper.OkOrNotModified(request, response, locations);
        })
        .WithName("GetLocations")
        .WithSummary("Returns all Location hubs including nested floors, zones, and architectural floor elements.");

        group.MapGet("/occupancy/report", async (
            string startDate,
            string endDate,
            DeskinationDbContext db,
            CancellationToken cancellationToken,
            string? locationId = null) =>
        {
            if (!DateOnly.TryParseExact(startDate?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
                !DateOnly.TryParseExact(endDate?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            {
                return Results.BadRequest(new { message = "startDate and endDate must be valid YYYY-MM-DD dates." });
            }

            if (end < start)
            {
                return Results.BadRequest(new { message = "endDate must be on or after startDate." });
            }

            var daySpan = end.DayNumber - start.DayNumber + 1;
            if (daySpan > 120)
            {
                return Results.BadRequest(new { message = "Date range cannot exceed 120 days." });
            }

            var startStr = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var endStr = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var trimmedLocationId = locationId?.Trim();
            var filterByLocation =
                !string.IsNullOrEmpty(trimmedLocationId) &&
                !string.Equals(trimmedLocationId, "all", StringComparison.OrdinalIgnoreCase);

            var locationQuery = db.Locations.AsNoTracking();
            if (filterByLocation)
            {
                locationQuery = locationQuery.Where(l => l.Id == trimmedLocationId);
            }

            var targetLocations = await locationQuery
                .OrderBy(l => l.Id)
                .Select(l => new { l.Id, l.Name, l.City, l.Country })
                .ToListAsync(cancellationToken);

            var desksQuery = db.Desks
                .AsNoTracking()
                .Where(d => d.Status == DeskStatus.Active);
            if (filterByLocation)
            {
                desksQuery = desksQuery.Where(d => d.LocationId == trimmedLocationId);
            }

            var activeDeskCounts = await desksQuery
                .GroupBy(d => d.LocationId)
                .Select(g => new { LocationId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.LocationId, x => x.Count, StringComparer.Ordinal, cancellationToken);

            var bookingsQuery = db.Bookings
                .AsNoTracking()
                .Where(b =>
                    string.Compare(b.Date, startStr) >= 0 &&
                    string.Compare(b.Date, endStr) <= 0);
            if (filterByLocation)
            {
                bookingsQuery = bookingsQuery.Where(b => b.LocationId == trimmedLocationId);
            }

            var rangeBookings = await bookingsQuery
                .Select(b => new
                {
                    b.Date,
                    b.LocationId,
                    b.DeskId,
                    b.Slot,
                    b.Status,
                    b.UserId,
                    b.UserName,
                    b.UserDepartment
                })
                .ToListAsync(cancellationToken);

            var bucketMap = new Dictionary<(string Date, string LocationId), (
                HashSet<string> DeskIds,
                HashSet<string> AttendeeNames,
                HashSet<string> AttendeeDepartments,
                List<string> OrderedNames,
                List<string> OrderedDepartments,
                int MorningCount,
                int AfternoonCount,
                int FullDayCount,
                int CheckedInCount,
                int CancellationsCount)>();
            var uniqueEmployeeIds = new HashSet<string>(StringComparer.Ordinal);

            foreach (var booking in rangeBookings)
            {
                var key = (booking.Date, booking.LocationId);
                if (!bucketMap.TryGetValue(key, out var bucket))
                {
                    bucket = (
                        new HashSet<string>(StringComparer.Ordinal),
                        new HashSet<string>(StringComparer.Ordinal),
                        new HashSet<string>(StringComparer.Ordinal),
                        new List<string>(),
                        new List<string>(),
                        0,
                        0,
                        0,
                        0,
                        0);
                }

                if (booking.Status == BookingStatus.Cancelled)
                {
                    bucket.CancellationsCount++;
                }
                else if (booking.Status != BookingStatus.Rejected)
                {
                    bucket.DeskIds.Add(booking.DeskId);
                    uniqueEmployeeIds.Add(booking.UserId);

                    if (bucket.AttendeeNames.Add(booking.UserName))
                    {
                        bucket.OrderedNames.Add(booking.UserName);
                    }

                    if (bucket.AttendeeDepartments.Add(booking.UserDepartment))
                    {
                        bucket.OrderedDepartments.Add(booking.UserDepartment);
                    }

                    if (booking.Slot == SlotType.Morning) bucket.MorningCount++;
                    else if (booking.Slot == SlotType.Afternoon) bucket.AfternoonCount++;
                    else if (booking.Slot == SlotType.FullDay) bucket.FullDayCount++;

                    if (booking.Status == BookingStatus.CheckedIn) bucket.CheckedInCount++;
                }

                bucketMap[key] = bucket;
            }

            var rows = new List<DailyOccupancyReportRow>(daySpan * targetLocations.Count);
            var totalRateSum = 0;
            var totalBookings = 0;
            var totalCancellations = 0;

            for (var d = start; d <= end; d = d.AddDays(1))
            {
                var iso = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (var loc in targetLocations)
                {
                    var totalDesks = activeDeskCounts.GetValueOrDefault(loc.Id, 0);
                    if (bucketMap.TryGetValue((iso, loc.Id), out var bucket))
                    {
                        var bookedDesksCount = bucket.DeskIds.Count;
                        var occupancyRate = totalDesks > 0
                            ? (int)Math.Round((double)bookedDesksCount / totalDesks * 100)
                            : 0;

                        totalRateSum += occupancyRate;
                        totalBookings += bucket.MorningCount + bucket.AfternoonCount + bucket.FullDayCount;
                        totalCancellations += bucket.CancellationsCount;

                        rows.Add(new DailyOccupancyReportRow(
                            Date: iso,
                            LocationId: loc.Id,
                            LocationName: loc.Name,
                            City: loc.City,
                            Country: loc.Country,
                            TotalDesks: totalDesks,
                            BookedDesksCount: bookedDesksCount,
                            OccupancyRate: occupancyRate,
                            MorningCount: bucket.MorningCount,
                            AfternoonCount: bucket.AfternoonCount,
                            FullDayCount: bucket.FullDayCount,
                            CheckedInCount: bucket.CheckedInCount,
                            UniqueAttendeesCount: bucket.OrderedNames.Count,
                            AttendeeNames: string.Join("; ", bucket.OrderedNames),
                            AttendeeDepartments: string.Join("; ", bucket.OrderedDepartments),
                            CancellationsCount: bucket.CancellationsCount));
                    }
                    else
                    {
                        rows.Add(new DailyOccupancyReportRow(
                            Date: iso,
                            LocationId: loc.Id,
                            LocationName: loc.Name,
                            City: loc.City,
                            Country: loc.Country,
                            TotalDesks: totalDesks,
                            BookedDesksCount: 0,
                            OccupancyRate: 0,
                            MorningCount: 0,
                            AfternoonCount: 0,
                            FullDayCount: 0,
                            CheckedInCount: 0,
                            UniqueAttendeesCount: 0,
                            AttendeeNames: string.Empty,
                            AttendeeDepartments: string.Empty,
                            CancellationsCount: 0));
                    }
                }
            }

            var avgOccupancy = rows.Count > 0 ? (int)Math.Round((double)totalRateSum / rows.Count) : 0;

            return Results.Ok(new DailyOccupancyReportResponse(
                Rows: rows,
                AvgOccupancy: avgOccupancy,
                TotalBookings: totalBookings,
                UniqueEmployees: uniqueEmployeeIds.Count,
                TotalCancellations: totalCancellations));
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetDailyOccupancyReport")
        .WithSummary("Returns authoritative daily occupancy report rows and aggregates across a YYYY-MM-DD range.");

        group.MapGet("/{id}", async (
            string id,
            HttpRequest request,
            HttpResponse response,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            var location = await db.Locations.AsNoTracking().FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
            return location is not null
                ? HttpCachingHelper.OkOrNotModified(request, response, location)
                : Results.NotFound(new { message = $"Location '{id}' not found." });
        })
        .WithName("GetLocationById")
        .WithSummary("Returns a single Location by ID.");

        group.MapPost("/", async (CreateLocationRequest request, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.City))
            {
                return Results.BadRequest(new { message = "Location Name and City are required." });
            }

            var locationId = !string.IsNullOrWhiteSpace(request.Id)
                ? request.Id.Trim()
                : $"loc-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

            var defaultFloorId = $"flr-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";
            var normalizedFloors = request.Floors is { Count: > 0 }
                ? request.Floors.Select((f, idx) =>
                {
                    var floorId = !string.IsNullOrWhiteSpace(f.Id) ? f.Id : $"{defaultFloorId}-{idx + 1}";
                    var zones = f.Zones is { Count: > 0 }
                        ? f.Zones.Select((z, zIdx) => new Zone(
                            Id: !string.IsNullOrWhiteSpace(z.Id) ? z.Id : $"zn-{floorId}-{zIdx + 1}",
                            FloorId: floorId,
                            Name: z.Name,
                            Code: z.Code,
                            Description: z.Description
                        )).ToList()
                        : new List<Zone>
                        {
                            new(
                                Id: $"zn-{floorId}-1",
                                FloorId: floorId,
                                Name: "Open Workspace Area",
                                Code: "ZONE-A",
                                Description: "General workstation seating"
                            )
                        };

                    return new Floor(
                        Id: floorId,
                        LocationId: locationId,
                        Name: f.Name,
                        Level: f.Level,
                        Zones: zones,
                        Elements: f.Elements ?? []
                    );
                }).ToList()
                : new List<Floor>
                {
                    new(
                        Id: defaultFloorId,
                        LocationId: locationId,
                        Name: "Main Floor 1",
                        Level: 1,
                        Zones:
                        [
                            new(
                                Id: $"zn-{defaultFloorId}-1",
                                FloorId: defaultFloorId,
                                Name: "Open Workspace Area",
                                Code: "ZONE-A",
                                Description: "General workstation seating"
                            )
                        ],
                        Elements: []
                    )
                };

            var created = new Location(
                Id: locationId,
                Name: request.Name.Trim(),
                City: request.City.Trim(),
                Country: !string.IsNullOrWhiteSpace(request.Country) ? request.Country.Trim() : "United Kingdom",
                Address: request.Address.Trim(),
                Timezone: !string.IsNullOrWhiteSpace(request.Timezone) ? request.Timezone.Trim() : "Europe/London",
                Floors: normalizedFloors,
                AdvanceBookingDaysLimit: request.AdvanceBookingDaysLimit ?? 30,
                OpeningHours: !string.IsNullOrWhiteSpace(request.OpeningHours)
                    ? request.OpeningHours.Trim()
                    : "08:00 - 19:30 (Mon - Fri)",
                Description: !string.IsNullOrWhiteSpace(request.Description)
                    ? request.Description.Trim()
                    : $"{request.Name.Trim()} regional office hub."
            );

            db.Locations.Add(created);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Created($"/api/locations/{created.Id}", created);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("CreateLocation")
        .WithSummary("Creates a new workplace Location hub.");

        group.MapPut("/{id}", async (string id, Location updated, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var existing = await db.Locations.FindAsync([id], cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Location '{id}' not found." });
            }

            var normalized = updated with { Id = id };
            db.Entry(existing).State = EntityState.Detached;
            db.Locations.Update(normalized);
            await db.SaveChangesAsync(cancellationToken);

            if (!string.Equals(existing.Name, normalized.Name, StringComparison.Ordinal))
            {
                await db.Bookings
                    .Where(b => b.LocationId == id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(b => b.LocationName, normalized.Name),
                        cancellationToken);
            }

            var previousFloorNames = existing.Floors.ToDictionary(f => f.Id, f => f.Name, StringComparer.Ordinal);
            var renamedFloors = normalized.Floors
                .Where(floor =>
                    previousFloorNames.TryGetValue(floor.Id, out var prevName) &&
                    !string.Equals(prevName, floor.Name, StringComparison.Ordinal))
                .ToList();

            if (renamedFloors.Count > 0)
            {
                var parameters = new object[1 + renamedFloors.Count * 2];
                parameters[0] = id;

                var caseClauses = new StringBuilder();
                var inPlaceholders = new List<string>(renamedFloors.Count);
                for (var i = 0; i < renamedFloors.Count; i++)
                {
                    var floorIdParamIdx = 1 + i * 2;
                    var floorNameParamIdx = 2 + i * 2;
                    parameters[floorIdParamIdx] = renamedFloors[i].Id;
                    parameters[floorNameParamIdx] = renamedFloors[i].Name;
                    caseClauses.Append($" WHEN {{{floorIdParamIdx}}} THEN {{{floorNameParamIdx}}}");
                    inPlaceholders.Add($"{{{floorIdParamIdx}}}");
                }

                var sql = $$"""
                    UPDATE "Bookings"
                    SET "FloorName" = CASE "FloorId"{{caseClauses}} ELSE "FloorName" END
                    WHERE "LocationId" = {0} AND "FloorId" IN ({{string.Join(", ", inPlaceholders)}})
                    """;

                await db.Database.ExecuteSqlRawAsync(sql, parameters, cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);

            return Results.Ok(normalized);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("UpdateLocation")
        .WithSummary("Updates an existing workplace Location.");

        group.MapDelete("/{id}", async (string id, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var exists = await db.Locations.AsNoTracking().AnyAsync(l => l.Id == id, cancellationToken);
            if (!exists)
            {
                return Results.NotFound(new { message = $"Location '{id}' not found." });
            }

            await db.Bookings.Where(b => b.LocationId == id).ExecuteDeleteAsync(cancellationToken);
            await db.Desks.Where(d => d.LocationId == id).ExecuteDeleteAsync(cancellationToken);
            var deletedLocations = await db.Locations.Where(l => l.Id == id).ExecuteDeleteAsync(cancellationToken);

            if (deletedLocations == 0)
            {
                await tx.RollbackAsync(cancellationToken);
                return Results.NotFound(new { message = $"Location '{id}' not found." });
            }

            await tx.CommitAsync(cancellationToken);
            return Results.NoContent();
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("DeleteLocation")
        .WithSummary("Deletes a Location and cascades deletion to all associated desks and bookings.");

        group.MapPut("/{locationId}/floors/{floorId}/elements", async (
            string locationId,
            string floorId,
            UpdateFloorElementsRequest request,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            var existing = await db.Locations.FindAsync([locationId], cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Location '{locationId}' not found." });
            }

            var targetFloor = existing.Floors.FirstOrDefault(f => f.Id == floorId);
            if (targetFloor is null)
            {
                return Results.NotFound(new { message = $"Floor '{floorId}' not found in location '{locationId}'." });
            }

            var updatedFloor = targetFloor with { Elements = request.Elements ?? [] };
            var updatedFloors = existing.Floors
                .Select(f => f.Id == floorId ? updatedFloor : f)
                .ToList();

            var updatedLocation = existing with { Floors = updatedFloors };
            db.Entry(existing).State = EntityState.Detached;
            db.Locations.Update(updatedLocation);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Ok(updatedFloor);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("UpdateFloorElements")
        .WithSummary("Updates the architectural FloorElement[] array on a specific floor.");

        group.MapGet("/{id}/occupancy", async (string id, string? date, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            var targetDate = string.IsNullOrWhiteSpace(date)
                ? BookingDomainRules.GetTodayUtcDateString()
                : date.Trim();

            var activeDesksCount = await db.Desks
                .AsNoTracking()
                .CountAsync(d => d.LocationId == id && d.Status == DeskStatus.Active, cancellationToken);

            if (activeDesksCount == 0)
            {
                return Results.Ok(new LocationOccupancyResponse(Total: 0, Booked: 0, Rate: 0));
            }

            var bookedDeskIds = await db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.LocationId == id &&
                    b.Date == targetDate &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected)
                .Select(b => b.DeskId)
                .Distinct()
                .CountAsync(cancellationToken);

            var rate = (int)Math.Round((double)bookedDeskIds / activeDesksCount * 100);
            return Results.Ok(new LocationOccupancyResponse(Total: activeDesksCount, Booked: bookedDeskIds, Rate: rate));
        })
        .WithName("GetLocationOccupancy")
        .WithSummary("Returns daily desk occupancy metrics for a location.");

        group.MapGet("/{id}/occupancy/range", async (
            string id,
            string startDate,
            string endDate,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!DateOnly.TryParseExact(startDate?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start) ||
                !DateOnly.TryParseExact(endDate?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var end))
            {
                return Results.BadRequest(new { message = "startDate and endDate must be valid YYYY-MM-DD dates." });
            }

            if (end < start)
            {
                return Results.BadRequest(new { message = "endDate must be on or after startDate." });
            }

            var daySpan = end.DayNumber - start.DayNumber + 1;
            if (daySpan > 90)
            {
                return Results.BadRequest(new { message = "Date range cannot exceed 90 days." });
            }

            var startStr = start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var endStr = end.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var activeDesksCount = await db.Desks
                .AsNoTracking()
                .CountAsync(d => d.LocationId == id && d.Status == DeskStatus.Active, cancellationToken);

            var result = new Dictionary<string, LocationOccupancyResponse>(daySpan, StringComparer.Ordinal);
            if (activeDesksCount == 0)
            {
                for (var d = start; d <= end; d = d.AddDays(1))
                {
                    result[d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)] =
                        new LocationOccupancyResponse(Total: 0, Booked: 0, Rate: 0);
                }

                return Results.Ok(result);
            }

            var activeBookingPairs = await db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.LocationId == id &&
                    string.Compare(b.Date, startStr) >= 0 &&
                    string.Compare(b.Date, endStr) <= 0 &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected)
                .Select(b => new { b.Date, b.DeskId })
                .ToListAsync(cancellationToken);

            var bookedCountByDate = activeBookingPairs
                .GroupBy(x => x.Date, StringComparer.Ordinal)
                .ToDictionary(
                    g => g.Key,
                    g => g.Select(x => x.DeskId).Distinct(StringComparer.Ordinal).Count(),
                    StringComparer.Ordinal);

            for (var d = start; d <= end; d = d.AddDays(1))
            {
                var iso = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                var booked = bookedCountByDate.GetValueOrDefault(iso, 0);
                var rate = (int)Math.Round((double)booked / activeDesksCount * 100);
                result[iso] = new LocationOccupancyResponse(Total: activeDesksCount, Booked: booked, Rate: rate);
            }

            return Results.Ok(result);
        })
        .WithName("GetLocationOccupancyRange")
        .WithSummary("Returns daily desk occupancy metrics for a location across a YYYY-MM-DD date range.");

        group.MapGet("/{id}/colleagues", async (string id, string? date, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            var targetDate = string.IsNullOrWhiteSpace(date)
                ? BookingDomainRules.GetTodayUtcDateString()
                : date.Trim();

            var colleaguesBookings = await db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.LocationId == id &&
                    b.Date == targetDate &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected)
                .ToListAsync(cancellationToken);

            return Results.Ok(colleaguesBookings);
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetColleaguesInOffice")
        .WithSummary("Returns active bookings for colleagues in the office on the specified date.");

        return app;
    }
}
