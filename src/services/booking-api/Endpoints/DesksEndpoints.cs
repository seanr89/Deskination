using System.Security.Claims;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Endpoints;

public static class DesksEndpoints
{
    public static IEndpointRouteBuilder MapDesksEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/desks")
            .WithTags("Desks")
            .RequireAuthorization(AuthPolicies.EmployeeOrAdmin);

        group.MapGet("/", async (
            DeskinationDbContext db,
            HttpRequest request,
            HttpResponse response,
            CancellationToken cancellationToken,
            string? locationId = null,
            string? floorId = null,
            string? zoneId = null,
            string? deskType = null,
            string? allocationType = null,
            string? status = null,
            string? search = null,
            int? limit = null,
            int? offset = null) =>
        {
            if (!PaginationHelper.TryValidateLimitAndOffset(
                    limit,
                    offset,
                    PaginationHelper.DefaultDesksLimit,
                    out var effectiveLimit,
                    out var effectiveOffset,
                    out var paginationError))
            {
                return paginationError!;
            }
            DeskType? parsedDeskType = null;
            if (!string.IsNullOrWhiteSpace(deskType))
            {
                if (!EnumQueryParser.TryParseEnum<DeskType>(deskType, out var deskTypeValue))
                {
                    return Results.BadRequest(new { message = $"Invalid deskType '{deskType}'." });
                }

                parsedDeskType = deskTypeValue;
            }

            DeskAllocationType? parsedAllocationType = null;
            if (!string.IsNullOrWhiteSpace(allocationType))
            {
                if (!EnumQueryParser.TryParseEnum<DeskAllocationType>(allocationType, out var allocationValue))
                {
                    return Results.BadRequest(new { message = $"Invalid allocationType '{allocationType}'." });
                }

                parsedAllocationType = allocationValue;
            }

            DeskStatus? parsedStatus = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!EnumQueryParser.TryParseEnum<DeskStatus>(status, out var statusValue))
                {
                    return Results.BadRequest(new { message = $"Invalid desk status '{status}'." });
                }

                parsedStatus = statusValue;
            }

            IQueryable<Desk> query = db.Desks.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(locationId))
            {
                var loc = locationId.Trim();
                query = query.Where(d => d.LocationId == loc);
            }

            if (!string.IsNullOrWhiteSpace(floorId))
            {
                var flr = floorId.Trim();
                query = query.Where(d => d.FloorId == flr);
            }

            if (!string.IsNullOrWhiteSpace(zoneId))
            {
                var zn = zoneId.Trim();
                query = query.Where(d => d.ZoneId == zn);
            }

            if (parsedDeskType.HasValue)
            {
                var targetDeskType = parsedDeskType.Value;
                query = query.Where(d => d.DeskType == targetDeskType);
            }

            if (parsedAllocationType.HasValue)
            {
                var targetAllocation = parsedAllocationType.Value;
                if (targetAllocation == DeskAllocationType.Unreserved)
                {
                    query = query.Where(d => d.AllocationType == null || d.AllocationType == DeskAllocationType.Unreserved);
                }
                else if (targetAllocation == DeskAllocationType.RequiresApproval)
                {
                    query = query.Where(d => d.AllocationType == DeskAllocationType.RequiresApproval || d.RequiresApproval == true);
                }
                else
                {
                    query = query.Where(d => d.AllocationType == targetAllocation);
                }
            }

            if (parsedStatus.HasValue)
            {
                var targetStatus = parsedStatus.Value;
                query = query.Where(d => d.Status == targetStatus);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var term = search.Trim();
                if (db.Database.IsNpgsql())
                {
                    var pattern = SearchQueryHelper.BuildContainsLikePattern(term);
                    query = query.Where(d =>
                        EF.Functions.ILike(d.Code, pattern) ||
                        EF.Functions.ILike(d.Name, pattern) ||
                        (d.DesignatedUserName != null && EF.Functions.ILike(d.DesignatedUserName, pattern)) ||
                        (d.DesignatedDepartment != null && EF.Functions.ILike(d.DesignatedDepartment, pattern)) ||
                        EF.Functions.ILike(DeskinationDbContext.EquipmentSearchText(d.Equipment), pattern));
                }
                else
                {
                    var termLower = term.ToLowerInvariant();
                    query = query.Where(d =>
                        d.Code.ToLower().Contains(termLower) ||
                        d.Name.ToLower().Contains(termLower) ||
                        (d.DesignatedUserName != null && d.DesignatedUserName.ToLower().Contains(termLower)) ||
                        (d.DesignatedDepartment != null && d.DesignatedDepartment.ToLower().Contains(termLower)) ||
                        d.Equipment.Any(eq => eq.ToLower().Contains(termLower)));
                }
            }

            var totalCount = await query.CountAsync(cancellationToken);

            query = query
                .OrderBy(d => d.LocationId)
                .ThenBy(d => d.FloorId)
                .ThenBy(d => d.Code)
                .ThenBy(d => d.Id);

            if (effectiveOffset > 0)
            {
                query = query.Skip(effectiveOffset);
            }

            var rows = await query.Take(effectiveLimit + 1).ToListAsync(cancellationToken);
            var hasMore = rows.Count > effectiveLimit;
            var items = hasMore ? rows.GetRange(0, effectiveLimit) : rows;

            PaginationHelper.ApplyPaginationHeaders(response, totalCount, hasMore);
            return HttpCachingHelper.OkOrNotModified(
                request,
                response,
                items,
                metadataSuffix: $"|total={totalCount}|hasMore={hasMore}");
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetDesks")
        .WithSummary("Returns bounded Desk[] inventory with optional filters and pagination headers.");

        group.MapGet("/availability", async (
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken,
            string? date = null,
            string? locationId = null,
            string? floorId = null) =>
        {
            var targetDate = string.IsNullOrWhiteSpace(date)
                ? BookingDomainRules.GetTodayUtcDateString()
                : date.Trim();

            IQueryable<Desk> deskQuery = db.Desks.AsNoTracking();
            IQueryable<Booking> bookingQuery = db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.Date == targetDate &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected);

            if (!string.IsNullOrWhiteSpace(locationId))
            {
                var loc = locationId.Trim();
                deskQuery = deskQuery.Where(d => d.LocationId == loc);
                bookingQuery = bookingQuery.Where(b => b.LocationId == loc);
            }

            if (!string.IsNullOrWhiteSpace(floorId))
            {
                var flr = floorId.Trim();
                deskQuery = deskQuery.Where(d => d.FloorId == flr);
                bookingQuery = bookingQuery.Where(b => b.FloorId == flr);
            }

            var desks = await deskQuery
                .Select(d => new BookingDomainRules.DeskAvailabilityDescriptor(
                    d.Id,
                    d.AllocationType,
                    d.DesignatedUserId,
                    d.DesignatedUserName,
                    d.DesignatedDepartment,
                    d.RequiresApproval))
                .ToListAsync(cancellationToken);

            if (desks.Count == 0)
            {
                return Results.Ok(new Dictionary<string, SlotAvailability>());
            }

            User? caller = desks.Any(d => d.AllocationType == DeskAllocationType.Designated)
                ? await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken)
                : null;

            var bookingsOnDate = await bookingQuery
                .Select(b => new BookingDomainRules.BookingSlotProjection(
                    b.DeskId,
                    b.Slot,
                    b.UserName,
                    b.UserDepartment))
                .ToListAsync(cancellationToken);

            var bookingsByDesk = bookingsOnDate
                .GroupBy(b => b.DeskId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IEnumerable<BookingDomainRules.BookingSlotProjection>)g, StringComparer.Ordinal);

            var result = new Dictionary<string, SlotAvailability>(desks.Count, StringComparer.Ordinal);
            foreach (var desk in desks)
            {
                var deskBookings = bookingsByDesk.TryGetValue(desk.Id, out var list) ? list : [];
                result[desk.Id] = BookingDomainRules.ComputeDeskAvailability(desk, deskBookings, caller);
            }

            return Results.Ok(result);
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetDesksAvailability")
        .WithSummary("Computes SlotAvailability map keyed by desk ID for the requested date and optional location/floor.");

        group.MapGet("/{id}", async (
            string id,
            HttpRequest request,
            HttpResponse response,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            var desk = await db.Desks.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, cancellationToken);
            return desk is not null
                ? HttpCachingHelper.OkOrNotModified(request, response, desk)
                : Results.NotFound(new { message = $"Desk '{id}' not found." });
        })
        .WithName("GetDeskById")
        .WithSummary("Returns a single Desk by ID.");

        group.MapGet("/{id}/availability", async (
            string id,
            string? date,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            var targetDesk = await db.Desks
                .AsNoTracking()
                .Where(d => d.Id == id)
                .Select(d => new BookingDomainRules.DeskAvailabilityDescriptor(
                    d.Id,
                    d.AllocationType,
                    d.DesignatedUserId,
                    d.DesignatedUserName,
                    d.DesignatedDepartment,
                    d.RequiresApproval))
                .FirstOrDefaultAsync(cancellationToken);

            if (targetDesk is null)
            {
                return Results.NotFound(new { message = $"Desk '{id}' not found." });
            }

            var targetDate = string.IsNullOrWhiteSpace(date)
                ? BookingDomainRules.GetTodayUtcDateString()
                : date.Trim();

            User? caller = targetDesk.AllocationType == DeskAllocationType.Designated
                ? await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken)
                : null;

            var deskBookings = await db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.DeskId == id &&
                    b.Date == targetDate &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected)
                .Select(b => new BookingDomainRules.BookingSlotProjection(
                    b.DeskId,
                    b.Slot,
                    b.UserName,
                    b.UserDepartment))
                .ToListAsync(cancellationToken);

            var availability = BookingDomainRules.ComputeDeskAvailability(targetDesk, deskBookings, caller);
            return Results.Ok(availability);
        })
        .WithName("GetDeskAvailability")
        .WithSummary("Computes SlotAvailability for a desk on the specified date relative to the authenticated caller.");

        group.MapPost("/", async (CreateDeskRequest request, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Code) || string.IsNullOrWhiteSpace(request.LocationId))
            {
                return Results.BadRequest(new { message = "Desk Code and LocationId are required." });
            }

            var position = request.Position ?? new DeskPosition(50, 50);
            if (!BookingDomainRules.IsValidDeskPosition(position))
            {
                return Results.BadRequest(new { message = "Desk Position X and Y coordinates must be between 0 and 100." });
            }

            if (!BookingDomainRules.IsValidDeskRotation(request.Rotation))
            {
                return Results.BadRequest(new { message = "Desk Rotation must be 0, 90, 180, or 270 degrees." });
            }

            var deskId = !string.IsNullOrWhiteSpace(request.Id)
                ? request.Id.Trim()
                : $"desk-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Guid.NewGuid().ToString("N")[..4]}";

            var created = new Desk(
                Id: deskId,
                Code: request.Code.Trim().ToUpperInvariant(),
                Name: !string.IsNullOrWhiteSpace(request.Name) ? request.Name.Trim() : $"Desk {request.Code.Trim()}",
                LocationId: request.LocationId.Trim(),
                FloorId: request.FloorId.Trim(),
                ZoneId: request.ZoneId.Trim(),
                DeskType: request.DeskType,
                AllocationType: request.AllocationType,
                DesignatedUserId: request.AllocationType == DeskAllocationType.Designated ? request.DesignatedUserId : null,
                DesignatedUserName: request.AllocationType == DeskAllocationType.Designated ? request.DesignatedUserName : null,
                DesignatedDepartment: request.AllocationType == DeskAllocationType.Designated ? request.DesignatedDepartment : null,
                RequiresApproval: request.AllocationType == DeskAllocationType.RequiresApproval ? true : request.RequiresApproval,
                Equipment: request.Equipment ?? ["Single 27\" 4K Monitor", "USB-C Dock"],
                Status: request.Status ?? DeskStatus.Active,
                Position: position,
                Rotation: request.Rotation,
                Notes: request.Notes
            );

            db.Desks.Add(created);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Created($"/api/desks/{created.Id}", created);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("CreateDesk")
        .WithSummary("Creates a new Desk in workstation inventory.");

        group.MapPut("/{id}", async (string id, Desk updated, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            if (!BookingDomainRules.IsValidDeskPosition(updated.Position))
            {
                return Results.BadRequest(new { message = "Desk Position X and Y coordinates must be between 0 and 100." });
            }

            if (!BookingDomainRules.IsValidDeskRotation(updated.Rotation))
            {
                return Results.BadRequest(new { message = "Desk Rotation must be 0, 90, 180, or 270 degrees." });
            }

            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var existing = await db.Desks.FindAsync([id], cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Desk '{id}' not found." });
            }

            var normalized = updated with { Id = id };
            db.Entry(existing).State = EntityState.Detached;
            db.Desks.Update(normalized);
            await db.SaveChangesAsync(cancellationToken);

            if (!string.Equals(existing.Code, normalized.Code, StringComparison.Ordinal) ||
                !string.Equals(existing.Name, normalized.Name, StringComparison.Ordinal))
            {
                await db.Bookings
                    .Where(b => b.DeskId == id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(b => b.DeskCode, normalized.Code)
                        .SetProperty(b => b.DeskName, normalized.Name),
                        cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);

            return Results.Ok(normalized);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("UpdateDesk")
        .WithSummary("Updates an existing Desk.");

        group.MapPatch("/{id}/allocation", async (
            string id,
            UpdateDeskAllocationRequest request,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            var existing = await db.Desks.FindAsync([id], cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Desk '{id}' not found." });
            }

            var isDesignated = request.AllocationType == DeskAllocationType.Designated;
            var updated = existing with
            {
                AllocationType = request.AllocationType,
                DesignatedUserId = isDesignated ? request.DesignatedUserId : null,
                DesignatedUserName = isDesignated ? request.DesignatedUserName : null,
                DesignatedDepartment = isDesignated ? request.DesignatedDepartment : null,
                RequiresApproval = request.AllocationType == DeskAllocationType.RequiresApproval
                    ? true
                    : request.RequiresApproval
            };

            db.Entry(existing).State = EntityState.Detached;
            db.Desks.Update(updated);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Ok(updated);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("UpdateDeskAllocation")
        .WithSummary("Updates a desk's allocation policy.");

        group.MapPatch("/{id}/position", async (
            string id,
            UpdateDeskPositionRequest request,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            if (!BookingDomainRules.IsValidDeskPosition(request.Position))
            {
                return Results.BadRequest(new { message = "Desk Position X and Y coordinates must be between 0 and 100." });
            }

            if (!BookingDomainRules.IsValidDeskRotation(request.Rotation))
            {
                return Results.BadRequest(new { message = "Desk Rotation must be 0, 90, 180, or 270 degrees." });
            }

            var existing = await db.Desks.FindAsync([id], cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Desk '{id}' not found." });
            }

            var updated = existing with
            {
                Position = request.Position,
                Rotation = request.Rotation ?? existing.Rotation
            };

            db.Entry(existing).State = EntityState.Detached;
            db.Desks.Update(updated);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Ok(updated);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("UpdateDeskPosition")
        .WithSummary("Updates a single desk's floorplan coordinates and rotation.");

        group.MapPatch("/positions", async (
            BatchUpdateDeskPositionsRequest request,
            DeskinationDbContext db,
            CancellationToken cancellationToken) =>
        {
            var updateMap = (request.Updates ?? [])
                .GroupBy(u => u.Id, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

            if (updateMap.Count == 0)
            {
                return Results.Ok(Array.Empty<Desk>());
            }

            foreach (var item in updateMap.Values)
            {
                if (!BookingDomainRules.IsValidDeskPosition(item.Position))
                {
                    return Results.BadRequest(new { message = $"Desk '{item.Id}' Position X and Y coordinates must be between 0 and 100." });
                }

                if (!BookingDomainRules.IsValidDeskRotation(item.Rotation))
                {
                    return Results.BadRequest(new { message = $"Desk '{item.Id}' Rotation must be 0, 90, 180, or 270 degrees." });
                }
            }

            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var targetIds = updateMap.Keys.ToList();
            var existingById = (await db.Desks
                    .AsNoTracking()
                    .Where(d => targetIds.Contains(d.Id))
                    .ToListAsync(cancellationToken))
                .ToDictionary(d => d.Id, StringComparer.Ordinal);

            var updatedDesks = new List<Desk>(existingById.Count);
            foreach (var (deskId, item) in updateMap)
            {
                if (!existingById.TryGetValue(deskId, out var existing))
                {
                    continue;
                }

                updatedDesks.Add(existing with
                {
                    Position = item.Position,
                    Rotation = item.Rotation ?? existing.Rotation
                });
            }

            if (updatedDesks.Count > 0)
            {
                db.Desks.UpdateRange(updatedDesks);
                await db.SaveChangesAsync(cancellationToken);
            }

            await tx.CommitAsync(cancellationToken);

            return Results.Ok(updatedDesks);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("BatchUpdateDeskPositions")
        .WithSummary("Batch-updates multiple desk positions and rotations in a single transaction.");

        group.MapDelete("/{id}", async (string id, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var exists = await db.Desks.AsNoTracking().AnyAsync(d => d.Id == id, cancellationToken);
            if (!exists)
            {
                return Results.NotFound(new { message = $"Desk '{id}' not found." });
            }

            await db.Bookings.Where(b => b.DeskId == id).ExecuteDeleteAsync(cancellationToken);
            var deletedDesks = await db.Desks.Where(d => d.Id == id).ExecuteDeleteAsync(cancellationToken);

            if (deletedDesks == 0)
            {
                await tx.RollbackAsync(cancellationToken);
                return Results.NotFound(new { message = $"Desk '{id}' not found." });
            }

            await tx.CommitAsync(cancellationToken);
            return Results.NoContent();
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("DeleteDesk")
        .WithSummary("Deletes a desk from inventory and cascades deletion to associated bookings.");

        return app;
    }
}
