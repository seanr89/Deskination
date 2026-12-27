using System.Globalization;
using System.Security.Claims;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Endpoints;

public static class BookingsEndpoints
{
    public static IEndpointRouteBuilder MapBookingsEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/bookings")
            .WithTags("Bookings")
            .RequireAuthorization(AuthPolicies.EmployeeOrAdmin);

        group.MapGet("/", async (
            DeskinationDbContext db,
            HttpResponse response,
            CancellationToken cancellationToken,
            string? locationId = null,
            string? floorId = null,
            string? deskId = null,
            string? userId = null,
            string? date = null,
            string? startDate = null,
            string? endDate = null,
            string? status = null,
            string? slot = null,
            string? search = null,
            int? limit = null,
            int? offset = null,
            string? cursor = null,
            bool? includeDetails = null) =>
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

            PaginationHelper.BookingCursor? decodedCursor = null;
            if (!string.IsNullOrWhiteSpace(cursor))
            {
                if (effectiveOffset > 0)
                {
                    return Results.BadRequest(new { message = "cursor and offset cannot be used together." });
                }

                if (!PaginationHelper.TryDecodeBookingCursor(cursor, out decodedCursor))
                {
                    return Results.BadRequest(new { message = "Invalid pagination cursor." });
                }
            }
            BookingStatus? parsedStatus = null;
            if (!string.IsNullOrWhiteSpace(status))
            {
                if (!EnumQueryParser.TryParseEnum<BookingStatus>(status, out var statusValue))
                {
                    return Results.BadRequest(new { message = $"Invalid booking status '{status}'." });
                }

                parsedStatus = statusValue;
            }

            SlotType? parsedSlot = null;
            if (!string.IsNullOrWhiteSpace(slot))
            {
                if (!EnumQueryParser.TryParseEnum<SlotType>(slot, out var slotValue))
                {
                    return Results.BadRequest(new { message = $"Invalid booking slot '{slot}'." });
                }

                parsedSlot = slotValue;
            }

            IQueryable<Booking> query = db.Bookings.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(locationId))
            {
                var loc = locationId.Trim();
                query = query.Where(b => b.LocationId == loc);
            }

            if (!string.IsNullOrWhiteSpace(floorId))
            {
                var flr = floorId.Trim();
                query = query.Where(b => b.FloorId == flr);
            }

            if (!string.IsNullOrWhiteSpace(deskId))
            {
                var dsk = deskId.Trim();
                query = query.Where(b => b.DeskId == dsk);
            }

            if (!string.IsNullOrWhiteSpace(userId))
            {
                var usr = userId.Trim();
                query = query.Where(b => b.UserId == usr);
            }

            if (!string.IsNullOrWhiteSpace(date))
            {
                var targetDate = date.Trim();
                query = query.Where(b => b.Date == targetDate);
            }

            if (!string.IsNullOrWhiteSpace(startDate))
            {
                var start = startDate.Trim();
                query = query.Where(b => b.Date.CompareTo(start) >= 0);
            }

            if (!string.IsNullOrWhiteSpace(endDate))
            {
                var end = endDate.Trim();
                query = query.Where(b => b.Date.CompareTo(end) <= 0);
            }

            if (parsedStatus.HasValue)
            {
                var targetStatus = parsedStatus.Value;
                query = query.Where(b => b.Status == targetStatus);
            }

            if (parsedSlot.HasValue)
            {
                var targetSlot = parsedSlot.Value;
                query = query.Where(b => b.Slot == targetSlot);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var termTrimmed = search.Trim();
                if (db.Database.IsNpgsql())
                {
                    var pattern = SearchQueryHelper.BuildContainsLikePattern(termTrimmed);
                    query = query.Where(b =>
                        EF.Functions.ILike(b.UserName, pattern) ||
                        EF.Functions.ILike(b.DeskCode, pattern) ||
                        EF.Functions.ILike(b.UserDepartment, pattern) ||
                        EF.Functions.ILike(b.LocationName, pattern) ||
                        (b.ApprovalReason != null && EF.Functions.ILike(b.ApprovalReason, pattern)));
                }
                else
                {
                    var termLower = termTrimmed.ToLowerInvariant();
                    query = query.Where(b =>
                        b.UserName.ToLower().Contains(termLower) ||
                        b.DeskCode.ToLower().Contains(termLower) ||
                        b.UserDepartment.ToLower().Contains(termLower) ||
                        b.LocationName.ToLower().Contains(termLower) ||
                        (b.ApprovalReason != null && b.ApprovalReason.ToLower().Contains(termLower)));
                }
            }

            var totalCount = await query.CountAsync(cancellationToken);

            query = query
                .OrderByDescending(b => b.Date)
                .ThenByDescending(b => b.CreatedAt)
                .ThenByDescending(b => b.Id);

            if (decodedCursor is not null)
            {
                var cDate = decodedCursor.Date;
                var cCreatedAt = decodedCursor.CreatedAt;
                var cId = decodedCursor.Id;
                query = query.Where(b =>
                    string.Compare(b.Date, cDate) < 0 ||
                    (b.Date == cDate && string.Compare(b.CreatedAt, cCreatedAt) < 0) ||
                    (b.Date == cDate && b.CreatedAt == cCreatedAt && string.Compare(b.Id, cId) < 0));
            }
            else if (effectiveOffset > 0)
            {
                query = query.Skip(effectiveOffset);
            }

            if (includeDetails == false)
            {
                var slimRows = await query
                    .Select(b => new BookingListItemDto(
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

                var slimHasMore = slimRows.Count > effectiveLimit;
                var slimItems = slimHasMore ? slimRows.GetRange(0, effectiveLimit) : slimRows;
                string? slimNextCursor = null;
                if (slimHasMore && slimItems.Count > 0)
                {
                    var last = slimItems[^1];
                    slimNextCursor = PaginationHelper.EncodeBookingCursor(
                        new PaginationHelper.BookingCursor(last.Date, last.CreatedAt, last.Id));
                }

                PaginationHelper.ApplyPaginationHeaders(response, totalCount, slimHasMore, slimNextCursor);
                return Results.Ok(slimItems);
            }

            var rows = await query.Take(effectiveLimit + 1).ToListAsync(cancellationToken);
            var hasMore = rows.Count > effectiveLimit;
            var items = hasMore ? rows.GetRange(0, effectiveLimit) : rows;
            string? nextCursor = null;
            if (hasMore && items.Count > 0)
            {
                var last = items[^1];
                nextCursor = PaginationHelper.EncodeBookingCursor(
                    new PaginationHelper.BookingCursor(last.Date, last.CreatedAt, last.Id));
            }

            PaginationHelper.ApplyPaginationHeaders(response, totalCount, hasMore, nextCursor);
            return Results.Ok(items);
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetBookings")
        .WithSummary("Returns bounded Booking[] records with optional query filters, keyset cursor pagination, and pagination headers.");

        group.MapGet("/{id}", async (string id, DeskinationDbContext db, CancellationToken cancellationToken) =>
        {
            var booking = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
            return booking is not null
                ? Results.Ok(booking)
                : Results.NotFound(new { message = $"Booking '{id}' not found." });
        })
        .WithName("GetBookingById")
        .WithSummary("Returns a single Booking by ID.");

        group.MapPost("/", async (
            CreateBookingRequest request,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var targetDesk = await db.Desks.AsNoTracking().FirstOrDefaultAsync(d => d.Id == request.DeskId, cancellationToken);
            if (targetDesk is null)
            {
                return Results.NotFound(new BookingActionResponse(
                    Success: false,
                    Message: "Desk not found."
                ));
            }

            // 1. Maintenance Block
            if (targetDesk.Status == DeskStatus.Maintenance)
            {
                return Results.BadRequest(new BookingActionResponse(
                    Success: false,
                    Message: "This desk is currently undergoing maintenance and cannot be booked."
                ));
            }

            // 2. Date Format, Past Date & Advance Booking Window Validation
            if (!BookingDomainRules.TryParseIsoDate(request.Date, out var parsedDate))
            {
                return Results.BadRequest(new BookingActionResponse(
                    Success: false,
                    Message: "Booking date must be a valid YYYY-MM-DD date."
                ));
            }

            var todayUtc = BookingDomainRules.GetTodayUtcDate();
            if (parsedDate < todayUtc)
            {
                return Results.BadRequest(new BookingActionResponse(
                    Success: false,
                    Message: "Booking date cannot be in the past."
                ));
            }

            var location = await db.Locations
                .AsNoTracking()
                .FirstOrDefaultAsync(l => l.Id == targetDesk.LocationId, cancellationToken);
            var advanceLimit = location?.AdvanceBookingDaysLimit > 0 ? location.AdvanceBookingDaysLimit : 30;
            if (parsedDate > todayUtc.AddDays(advanceLimit))
            {
                return Results.BadRequest(new BookingActionResponse(
                    Success: false,
                    Message: $"Booking date cannot be more than {advanceLimit} days in advance for this location."
                ));
            }

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            var targetDate = parsedDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

            var activeBookingsOnDate = await db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.Date == targetDate &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected &&
                    (b.DeskId == targetDesk.Id || b.UserId == caller.Id))
                .ToListAsync(cancellationToken);

            var deskBookingsOnDate = activeBookingsOnDate
                .Where(b => string.Equals(b.DeskId, targetDesk.Id, StringComparison.Ordinal))
                .ToList();

            var availability = BookingDomainRules.ComputeDeskAvailability(targetDesk, deskBookingsOnDate, caller);
            var isApprovalRequest = request.IsApprovalRequest == true ||
                                    ((availability.RequiresApproval == true) && !caller.Role.HasAdminPrivileges());

            // 2. Desk Allocation Policy (Designated Desk check)
            if (availability.IsDesignatedToOther == true && !caller.Role.HasAdminPrivileges() && !isApprovalRequest)
            {
                return Results.Json(
                    new BookingActionResponse(
                        Success: false,
                        Message: $"This workstation is designated for {availability.DesignatedUser ?? "another colleague"}. You may submit an approval request or select an unreserved hot desk."
                    ),
                    statusCode: StatusCodes.Status403Forbidden);
            }

            // 3. Desk Slot Conflict Check
            var hasDeskConflict = deskBookingsOnDate
                .Any(b => BookingDomainRules.SlotsOverlap(b.Slot, request.Slot));

            if (hasDeskConflict)
            {
                var slotLabel = request.Slot switch
                {
                    SlotType.Morning => "morning period",
                    SlotType.Afternoon => "afternoon period",
                    _ => "full day booking"
                };

                return Results.Conflict(new BookingActionResponse(
                    Success: false,
                    Message: $"Desk is already reserved or unavailable for the {slotLabel}."
                ));
            }

            // 4. User Double-Booking Prevention
            var userConflict = activeBookingsOnDate
                .Where(b => string.Equals(b.UserId, caller.Id, StringComparison.Ordinal))
                .FirstOrDefault(b => BookingDomainRules.SlotsOverlap(b.Slot, request.Slot));

            if (userConflict is not null)
            {
                return Results.Conflict(new BookingActionResponse(
                    Success: false,
                    Message: $"You already have an active booking or pending request on this date ({userConflict.DeskCode})."
                ));
            }

            var floor = location?.Floors.FirstOrDefault(f => f.Id == targetDesk.FloorId);

            var initialStatus = isApprovalRequest && !caller.Role.HasAdminPrivileges()
                ? BookingStatus.PendingApproval
                : BookingStatus.Confirmed;

            var prefix = initialStatus == BookingStatus.PendingApproval ? "req" : "bkg";
            var bookingId = $"{prefix}-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-{Guid.NewGuid().ToString("N")[..4]}";
            var justification = request.ApprovalReason ?? request.Notes;

            var newBooking = new Booking(
                Id: bookingId,
                DeskId: targetDesk.Id,
                DeskCode: targetDesk.Code,
                DeskName: targetDesk.Name,
                LocationId: targetDesk.LocationId,
                LocationName: location?.Name ?? "Main Office",
                FloorId: targetDesk.FloorId,
                FloorName: floor?.Name ?? "Level 1",
                UserId: caller.Id,
                UserName: caller.Name,
                UserEmail: caller.Email.Trim().ToLowerInvariant(),
                UserDepartment: caller.Department,
                Date: targetDate,
                Slot: request.Slot,
                Status: initialStatus,
                CreatedAt: DateTimeOffset.UtcNow.ToString("O"),
                Notes: request.Notes ?? request.ApprovalReason,
                ApprovalReason: initialStatus == BookingStatus.PendingApproval
                    ? (justification ?? "Standard reservation request for restricted workstation.")
                    : request.ApprovalReason
            );

            db.Bookings.Add(newBooking);
            await db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);

            var slotDisplay = request.Slot switch
            {
                SlotType.Morning => "morning",
                SlotType.Afternoon => "afternoon",
                _ => "full day"
            };

            var message = initialStatus == BookingStatus.PendingApproval
                ? $"Reservation request for {targetDesk.Code} submitted to office management! You will be notified once reviewed."
                : $"Successfully booked {targetDesk.Code} for {slotDisplay}!";

            return Results.Created(
                $"/api/bookings/{newBooking.Id}",
                new BookingActionResponse(Success: true, Message: message, Booking: newBooking));
        })
        .RequireRateLimiting(RateLimitPolicies.BookingMutations)
        .WithName("CreateBooking")
        .WithSummary("Creates an instant desk booking or an approval request inside a database transaction.");

        group.MapPut("/{id}", async (
            string id,
            UpdateBookingRequest request,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var existing = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Booking '{id}' not found." });
            }

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            if (!caller.Role.HasAdminPrivileges() && !string.Equals(existing.UserId, caller.Id, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Forbid();
            }

            var targetSlot = request.Slot ?? existing.Slot;
            if (targetSlot != existing.Slot && BookingDomainRules.IsActiveBooking(existing.Status))
            {
                var conflictingBookings = await db.Bookings
                    .AsNoTracking()
                    .Where(b =>
                        b.Date == existing.Date &&
                        b.Id != existing.Id &&
                        b.Status != BookingStatus.Cancelled &&
                        b.Status != BookingStatus.Rejected &&
                        (b.DeskId == existing.DeskId || b.UserId == existing.UserId))
                    .Select(b => new { b.DeskId, b.UserId, b.Slot, b.DeskCode })
                    .ToListAsync(cancellationToken);

                var conflict = conflictingBookings
                    .Where(b => string.Equals(b.DeskId, existing.DeskId, StringComparison.Ordinal))
                    .Any(b => BookingDomainRules.SlotsOverlap(b.Slot, targetSlot));

                if (conflict)
                {
                    return Results.Conflict(new { message = "Requested time slot conflicts with an existing booking on this desk." });
                }

                var userConflict = conflictingBookings
                    .Where(b => string.Equals(b.UserId, existing.UserId, StringComparison.Ordinal))
                    .FirstOrDefault(b => BookingDomainRules.SlotsOverlap(b.Slot, targetSlot));

                if (userConflict is not null)
                {
                    return Results.Conflict(new
                    {
                        message = $"You already have an active booking or pending request on this date ({userConflict.DeskCode})."
                    });
                }
            }

            var updatedNotes = request.Notes ?? existing.Notes;

            await db.Bookings
                .Where(b => b.Id == id)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(b => b.Slot, targetSlot)
                    .SetProperty(b => b.Notes, updatedNotes),
                    cancellationToken);
            await tx.CommitAsync(cancellationToken);

            var updated = existing with
            {
                Slot = targetSlot,
                Notes = updatedNotes
            };

            return Results.Ok(updated);
        })
        .RequireRateLimiting(RateLimitPolicies.BookingMutations)
        .WithName("UpdateBooking")
        .WithSummary("Updates an existing booking's slot or notes.");

        group.MapDelete("/{id}", async (
            string id,
            string? reason,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            return await CancelBookingInternalAsync(id, reason, principal, db, userContext, cancellationToken);
        })
        .RequireRateLimiting(RateLimitPolicies.BookingMutations)
        .WithName("DeleteCancelBooking")
        .WithSummary("Cancels an active reservation or withdraws a pending request.");

        group.MapPost("/{id}/cancel", async (
            string id,
            CancelBookingRequest? request,
            string? reason,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            var effectiveReason = request?.Reason ?? reason;
            return await CancelBookingInternalAsync(id, effectiveReason, principal, db, userContext, cancellationToken);
        })
        .RequireRateLimiting(RateLimitPolicies.BookingMutations)
        .WithName("CancelBooking")
        .WithSummary("Cancels an active reservation or withdraws a pending request.");

        group.MapPost("/{id}/check-in", async (
            string id,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            var existing = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Booking '{id}' not found." });
            }

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            if (!caller.Role.HasAdminPrivileges() && !string.Equals(existing.UserId, caller.Id, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Forbid();
            }

            if (existing.Status != BookingStatus.Confirmed)
            {
                return Results.BadRequest(new { message = $"Only confirmed bookings can be checked into (current status: {existing.Status})." });
            }

            var checkInAt = DateTimeOffset.UtcNow.ToString("O");
            var affected = await db.Bookings
                .Where(b => b.Id == id && b.Status == BookingStatus.Confirmed)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(b => b.Status, BookingStatus.CheckedIn)
                    .SetProperty(b => b.CheckInAt, checkInAt),
                    cancellationToken);

            if (affected == 0)
            {
                return Results.BadRequest(new { message = $"Only confirmed bookings can be checked into (booking '{id}' status changed)." });
            }

            var updated = existing with
            {
                Status = BookingStatus.CheckedIn,
                CheckInAt = checkInAt
            };

            return Results.Ok(updated);
        })
        .RequireRateLimiting(RateLimitPolicies.BookingMutations)
        .WithName("CheckInBooking")
        .WithSummary("Checks in to a confirmed booking.");

        group.MapPost("/{id}/approve", async (
            string id,
            ApproveBookingRequest? request,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var existing = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Booking '{id}' not found." });
            }

            if (existing.Status != BookingStatus.PendingApproval)
            {
                return Results.BadRequest(new { message = $"Only pending_approval bookings can be approved (current status: {existing.Status})." });
            }

            var conflictingBookings = await db.Bookings
                .AsNoTracking()
                .Where(b =>
                    b.Date == existing.Date &&
                    b.Id != existing.Id &&
                    b.Status != BookingStatus.Cancelled &&
                    b.Status != BookingStatus.Rejected &&
                    (b.DeskId == existing.DeskId || b.UserId == existing.UserId))
                .Select(b => new { b.DeskId, b.UserId, b.Slot })
                .ToListAsync(cancellationToken);

            var hasDeskConflict = conflictingBookings
                .Where(b => string.Equals(b.DeskId, existing.DeskId, StringComparison.Ordinal))
                .Any(b => BookingDomainRules.SlotsOverlap(b.Slot, existing.Slot));

            if (hasDeskConflict)
            {
                return Results.Conflict(new { message = "Requested time slot conflicts with an existing booking on this desk." });
            }

            var hasUserConflict = conflictingBookings
                .Where(b => string.Equals(b.UserId, existing.UserId, StringComparison.Ordinal))
                .Any(b => BookingDomainRules.SlotsOverlap(b.Slot, existing.Slot));

            if (hasUserConflict)
            {
                return Results.Conflict(new { message = "User already has an active overlapping booking on this date." });
            }

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            var reviewedAt = DateTimeOffset.UtcNow.ToString("O");
            var reviewNotes = !string.IsNullOrWhiteSpace(request?.Note)
                ? request.Note.Trim()
                : "Approved by office manager";

            var affected = await db.Bookings
                .Where(b => b.Id == id && b.Status == BookingStatus.PendingApproval)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(b => b.Status, BookingStatus.Confirmed)
                    .SetProperty(b => b.ReviewedBy, caller.Name)
                    .SetProperty(b => b.ReviewedAt, reviewedAt)
                    .SetProperty(b => b.ReviewNotes, reviewNotes),
                    cancellationToken);

            if (affected == 0)
            {
                await tx.RollbackAsync(cancellationToken);
                return Results.BadRequest(new { message = $"Only pending_approval bookings can be approved (booking '{id}' status changed)." });
            }

            await tx.CommitAsync(cancellationToken);

            var updated = existing with
            {
                Status = BookingStatus.Confirmed,
                ReviewedBy = caller.Name,
                ReviewedAt = reviewedAt,
                ReviewNotes = reviewNotes
            };

            return Results.Ok(updated);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .RequireRateLimiting(RateLimitPolicies.BookingMutations)
        .WithName("ApproveBookingRequest")
        .WithSummary("Manager approves a pending_approval reservation request.");

        group.MapPost("/{id}/reject", async (
            string id,
            RejectBookingRequest? request,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            var existing = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"Booking '{id}' not found." });
            }

            if (existing.Status != BookingStatus.PendingApproval)
            {
                return Results.BadRequest(new { message = $"Only pending_approval bookings can be rejected (current status: {existing.Status})." });
            }

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            var reviewedAt = DateTimeOffset.UtcNow.ToString("O");
            var reviewNotes = !string.IsNullOrWhiteSpace(request?.Reason)
                ? request.Reason.Trim()
                : "Declined by office manager";

            var affected = await db.Bookings
                .Where(b => b.Id == id && b.Status == BookingStatus.PendingApproval)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(b => b.Status, BookingStatus.Rejected)
                    .SetProperty(b => b.ReviewedBy, caller.Name)
                    .SetProperty(b => b.ReviewedAt, reviewedAt)
                    .SetProperty(b => b.ReviewNotes, reviewNotes),
                    cancellationToken);

            if (affected == 0)
            {
                return Results.BadRequest(new { message = $"Only pending_approval bookings can be rejected (booking '{id}' status changed)." });
            }

            var updated = existing with
            {
                Status = BookingStatus.Rejected,
                ReviewedBy = caller.Name,
                ReviewedAt = reviewedAt,
                ReviewNotes = reviewNotes
            };

            return Results.Ok(updated);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .RequireRateLimiting(RateLimitPolicies.BookingMutations)
        .WithName("RejectBookingRequest")
        .WithSummary("Manager declines a pending_approval reservation request.");

        return app;
    }

    private static async Task<IResult> CancelBookingInternalAsync(
        string id,
        string? reason,
        ClaimsPrincipal principal,
        DeskinationDbContext db,
        RequestUserContext userContext,
        CancellationToken cancellationToken)
    {
        var existing = await db.Bookings.AsNoTracking().FirstOrDefaultAsync(b => b.Id == id, cancellationToken);
        if (existing is null)
        {
            return Results.NotFound(new { message = $"Booking '{id}' not found." });
        }

        var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
        if (!caller.Role.HasAdminPrivileges() && !string.Equals(existing.UserId, caller.Id, StringComparison.OrdinalIgnoreCase))
        {
            return Results.Forbid();
        }

        if (!BookingDomainRules.IsActiveBooking(existing.Status))
        {
            return Results.BadRequest(new { message = $"Booking '{id}' cannot be cancelled because its status is already '{existing.Status}'." });
        }

        var updatedNotes = !string.IsNullOrWhiteSpace(reason)
            ? $"{(!string.IsNullOrWhiteSpace(existing.Notes) ? existing.Notes + " | " : string.Empty)}Cancellation: {reason.Trim()}"
            : existing.Notes;

        var cancelledAt = DateTimeOffset.UtcNow.ToString("O");
        var affected = await db.Bookings
            .Where(b => b.Id == id && b.Status != BookingStatus.Cancelled && b.Status != BookingStatus.Rejected)
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(b => b.Status, BookingStatus.Cancelled)
                .SetProperty(b => b.CancelledAt, cancelledAt)
                .SetProperty(b => b.Notes, updatedNotes),
                cancellationToken);

        if (affected == 0)
        {
            return Results.BadRequest(new { message = $"Booking '{id}' cannot be cancelled because its status is no longer active." });
        }

        var updated = existing with
        {
            Status = BookingStatus.Cancelled,
            CancelledAt = cancelledAt,
            Notes = updatedNotes
        };

        return Results.Ok(updated);
    }
}
