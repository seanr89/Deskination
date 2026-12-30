using System.Security.Claims;
using BookingApi.Auth;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.EntityFrameworkCore;

namespace BookingApi.Endpoints;

public static class UsersEndpoints
{
    public static IEndpointRouteBuilder MapUsersEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/users")
            .WithTags("Users")
            .RequireAuthorization(AuthPolicies.EmployeeOrAdmin);

        group.MapGet("/", async (
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            BootstrapOwnerOptions ownerOptions,
            HttpResponse response,
            CancellationToken cancellationToken,
            string? search = null,
            string? department = null,
            string? role = null,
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
            Role? parsedRole = null;
            if (!string.IsNullOrWhiteSpace(role))
            {
                if (!EnumQueryParser.TryParseEnum<Role>(role, out var roleValue))
                {
                    return Results.BadRequest(new { message = $"Invalid role '{role}'." });
                }

                parsedRole = roleValue;
            }

            var caller = await userContext.ResolveAuthenticatedUserAsync(principal, cancellationToken);
            var callerId = caller.Profile.Id;
            var includeAllEmails = caller.Role.HasAdminPrivileges();
            var isManager = caller.Role == Role.Manager;

            var isNpgsql = db.Database.IsNpgsql();
            IQueryable<User> query = db.Users.AsNoTracking();

            if (!string.IsNullOrWhiteSpace(managerId))
            {
                var requestedManagerId = managerId.Trim();
                var effectiveManagerId = string.Equals(requestedManagerId, "me", StringComparison.OrdinalIgnoreCase)
                    ? callerId
                    : requestedManagerId;

                if (!includeAllEmails && (!isManager || !string.Equals(effectiveManagerId, callerId, StringComparison.Ordinal)))
                {
                    return Results.Json(
                        new { message = "You do not have permission to filter users by this manager." },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                query = query.Where(u => u.ManagerId == effectiveManagerId);
            }

            if (!string.IsNullOrWhiteSpace(department))
            {
                var deptLower = department.Trim().ToLowerInvariant();
                query = query.Where(u => u.Department.ToLower() == deptLower);
            }

            if (parsedRole.HasValue)
            {
                var targetRole = parsedRole.Value;
                query = query.Where(u => u.Role == targetRole);
            }

            if (!string.IsNullOrWhiteSpace(search))
            {
                var termTrimmed = search.Trim();
                if (isNpgsql)
                {
                    var pattern = SearchQueryHelper.BuildContainsLikePattern(termTrimmed);
                    query = includeAllEmails
                        ? query.Where(u =>
                            EF.Functions.ILike(u.Name, pattern) ||
                            EF.Functions.ILike(u.Email, pattern) ||
                            EF.Functions.ILike(u.Department, pattern) ||
                            EF.Functions.ILike(u.JobTitle, pattern))
                        : isManager
                        ? query.Where(u =>
                            EF.Functions.ILike(u.Name, pattern) ||
                            (u.ManagerId == callerId && EF.Functions.ILike(u.Email, pattern)) ||
                            EF.Functions.ILike(u.Department, pattern) ||
                            EF.Functions.ILike(u.JobTitle, pattern))
                        : query.Where(u =>
                            EF.Functions.ILike(u.Name, pattern) ||
                            EF.Functions.ILike(u.Department, pattern) ||
                            EF.Functions.ILike(u.JobTitle, pattern));
                }
                else
                {
                    var termLower = termTrimmed.ToLowerInvariant();
                    query = includeAllEmails
                        ? query.Where(u =>
                            u.Name.ToLower().Contains(termLower) ||
                            u.Email.ToLower().Contains(termLower) ||
                            u.Department.ToLower().Contains(termLower) ||
                            u.JobTitle.ToLower().Contains(termLower))
                        : isManager
                        ? query.Where(u =>
                            u.Name.ToLower().Contains(termLower) ||
                            (u.ManagerId == callerId && u.Email.ToLower().Contains(termLower)) ||
                            u.Department.ToLower().Contains(termLower) ||
                            u.JobTitle.ToLower().Contains(termLower))
                        : query.Where(u =>
                            u.Name.ToLower().Contains(termLower) ||
                            u.Department.ToLower().Contains(termLower) ||
                            u.JobTitle.ToLower().Contains(termLower));
                }
            }

            var totalCount = await query.CountAsync(cancellationToken);

            query = query
                .OrderBy(u => u.Name)
                .ThenBy(u => u.Id);

            if (effectiveOffset > 0)
            {
                query = query.Skip(effectiveOffset);
            }

            var projectedQuery = includeAllEmails
                ? query.Select(u => new UserDirectoryItemDto(
                    u.Id,
                    u.Name,
                    u.Role,
                    u.Department,
                    u.JobTitle,
                    u.AvatarColor,
                    u.Email,
                    u.ManagerId))
                : isManager
                ? query.Select(u => new UserDirectoryItemDto(
                    u.Id,
                    u.Name,
                    u.Role,
                    u.Department,
                    u.JobTitle,
                    u.AvatarColor,
                    u.ManagerId == callerId ? u.Email : null,
                    u.ManagerId))
                : query.Select(u => new UserDirectoryItemDto(
                    u.Id,
                    u.Name,
                    u.Role,
                    u.Department,
                    u.JobTitle,
                    u.AvatarColor,
                    null,
                    u.ManagerId));

            var rows = await projectedQuery.Take(effectiveLimit + 1).ToListAsync(cancellationToken);
            var hasMore = rows.Count > effectiveLimit;
            var items = hasMore ? rows.GetRange(0, effectiveLimit) : rows;

            PaginationHelper.ApplyPaginationHeaders(response, totalCount, hasMore);
            return Results.Ok(items);
        })
        .RequireRateLimiting(RateLimitPolicies.SearchQueries)
        .WithName("GetUsers")
        .WithSummary("Returns bounded workspace UserDirectoryItemDto records (email included for admins/owners, and direct reports for managers) with optional filters and pagination headers.");

        group.MapGet("/me", async (
            ClaimsPrincipal principal,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            var profile = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);
            return Results.Ok(profile);
        })
        .WithName("GetCurrentUserProfile")
        .WithSummary("Returns the Deskination User domain record for the authenticated caller.");

        group.MapPut("/me", async (
            UpsertUserRequest request,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            BootstrapOwnerOptions ownerOptions,
            CancellationToken cancellationToken) =>
        {
            var uid = (principal.GetFirebaseUid() ?? "unknown-uid").Trim();
            var principalEmail = principal.GetEmail()?.Trim();
            var callerEmail = (!string.IsNullOrWhiteSpace(principalEmail)
                ? principalEmail
                : $"{uid}@firebase.local").ToLowerInvariant();
            var serverRole = principal.ResolveRole(ownerOptions);

            var prefixedUid = $"usr-{uid}";
            var candidateIds = FirebaseAuthExtensions.BuildCandidateUserIds(uid);

            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var existing = await FirebaseAuthExtensions.FindUserByEmailOrIdsAsync(
                db,
                principalEmail,
                candidateIds,
                cancellationToken);

            var bootstrapRole = FirebaseAuthExtensions.TryResolveBootstrapRole(callerEmail, ownerOptions);
            var isBootstrapOwner =
                bootstrapRole == Role.Owner ||
                string.Equals(existing?.Id, ownerOptions.NormalizedId, StringComparison.OrdinalIgnoreCase);

            var effectiveRole = isBootstrapOwner
                ? Role.Owner
                : bootstrapRole.HasValue
                ? RoleExtensions.MaxRole(bootstrapRole.Value, RoleExtensions.MaxRole(serverRole, existing?.Role ?? Role.Employee))
                : RoleExtensions.MaxRole(serverRole, existing?.Role ?? Role.Employee);

            var normalizedExistingEmail = existing?.Email.Trim().ToLowerInvariant();

            var upserted = new User(
                Id: existing?.Id ?? prefixedUid,
                Name: !string.IsNullOrWhiteSpace(request.Name) ? request.Name.Trim() : (existing?.Name ?? principal.GetDisplayName()),
                Email: !string.IsNullOrWhiteSpace(normalizedExistingEmail) ? normalizedExistingEmail : callerEmail,
                Role: effectiveRole,
                Department: !string.IsNullOrWhiteSpace(request.Department)
                    ? request.Department.Trim()
                    : (existing?.Department ?? "General Operations"),
                JobTitle: !string.IsNullOrWhiteSpace(request.JobTitle)
                    ? request.JobTitle.Trim()
                    : (existing?.JobTitle ?? "Team Member"),
                AvatarColor: !string.IsNullOrWhiteSpace(request.AvatarColor)
                    ? request.AvatarColor.Trim()
                    : (existing?.AvatarColor ?? "bg-indigo-600"),
                ManagerId: existing?.ManagerId
            );

            await SaveUserWithDenormalizedSyncAsync(db, upserted, existing, cancellationToken);
            await tx.CommitAsync(cancellationToken);

            return Results.Ok(upserted);
        })
        .WithName("UpsertCurrentUserProfile")
        .WithSummary("Synchronizes/upserts the authenticated Firebase user's workspace profile.");

        group.MapGet("/{id}", async (
            string id,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            CancellationToken cancellationToken) =>
        {
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (user is null)
            {
                return Results.NotFound(new { message = $"User '{id}' not found." });
            }

            var caller = await userContext.ResolveAuthenticatedUserAsync(principal, cancellationToken);
            var canViewEmail =
                caller.Role.HasAdminPrivileges() ||
                string.Equals(caller.Profile.Id, user.Id, StringComparison.Ordinal) ||
                (caller.Role == Role.Manager && string.Equals(user.ManagerId, caller.Profile.Id, StringComparison.Ordinal));

            return Results.Ok(new UserDirectoryItemDto(
                user.Id,
                user.Name,
                user.Role,
                user.Department,
                user.JobTitle,
                user.AvatarColor,
                canViewEmail ? user.Email : null,
                user.ManagerId));
        })
        .WithName("GetUserById")
        .WithSummary("Returns a single User by ID with directory-aligned email visibility.");

        group.MapPost("/", async (
            CreateUserRequest request,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            BootstrapOwnerOptions ownerOptions,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Name) || string.IsNullOrWhiteSpace(request.Email))
            {
                return Results.BadRequest(new { message = "Name and Email are required." });
            }

            var requestedRole = request.Role ?? Role.Employee;

            var trimmedEmail = request.Email.Trim();
            var emailLower = trimmedEmail.ToLowerInvariant();
            var requestedId = !string.IsNullOrWhiteSpace(request.Id)
                ? request.Id.Trim()
                : null;
            var requestedIdLower = requestedId?.ToLowerInvariant();
            IReadOnlyList<string> candidateIds = requestedId is not null && requestedIdLower is not null
                ? new[] { requestedId, requestedIdLower }.Distinct(StringComparer.Ordinal).ToArray()
                : [];

            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);

            await using var tx = await db.Database.BeginTransactionAsync(cancellationToken);

            var existing = await FirebaseAuthExtensions.FindUserByEmailOrIdsAsync(
                db,
                trimmedEmail,
                candidateIds,
                cancellationToken);

            var targetBootstrapRole = FirebaseAuthExtensions.TryResolveBootstrapRole(emailLower, ownerOptions);
            var isBootstrapOwnerTarget =
                targetBootstrapRole == Role.Owner ||
                string.Equals(existing?.Id, ownerOptions.NormalizedId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(requestedId, ownerOptions.NormalizedId, StringComparison.OrdinalIgnoreCase);

            if ((requestedRole == Role.Owner || existing?.Role == Role.Owner || isBootstrapOwnerTarget) &&
                caller.Role != Role.Owner)
            {
                return Results.Json(
                    new { message = "Only a Platform Owner can assign or modify Owner-level accounts." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var userId = existing?.Id
                ?? requestedId
                ?? $"usr-custom-{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}";

            var effectiveRole = isBootstrapOwnerTarget
                ? Role.Owner
                : RoleExtensions.MaxRole(existing?.Role ?? Role.Employee, requestedRole);

            var resolvedManagerId = existing?.ManagerId;
            if (request.ManagerId is not null)
            {
                var trimmedManagerId = request.ManagerId.Trim();
                if (string.IsNullOrEmpty(trimmedManagerId))
                {
                    resolvedManagerId = null;
                }
                else
                {
                    if (string.Equals(trimmedManagerId, userId, StringComparison.Ordinal))
                    {
                        return Results.BadRequest(new { message = "A user cannot be assigned as their own manager." });
                    }

                    var managerExists = await db.Users
                        .AsNoTracking()
                        .AnyAsync(u => u.Id == trimmedManagerId, cancellationToken);
                    if (!managerExists)
                    {
                        return Results.BadRequest(new { message = $"Manager '{trimmedManagerId}' not found." });
                    }

                    resolvedManagerId = trimmedManagerId;
                }
            }

            var created = new User(
                Id: userId,
                Name: request.Name.Trim(),
                Email: emailLower,
                Role: effectiveRole,
                Department: !string.IsNullOrWhiteSpace(request.Department) ? request.Department.Trim() : "General Operations",
                JobTitle: !string.IsNullOrWhiteSpace(request.JobTitle) ? request.JobTitle.Trim() : "Team Member",
                AvatarColor: !string.IsNullOrWhiteSpace(request.AvatarColor) ? request.AvatarColor.Trim() : "bg-indigo-600",
                ManagerId: resolvedManagerId
            );

            await SaveUserWithDenormalizedSyncAsync(db, created, existing, cancellationToken);
            await tx.CommitAsync(cancellationToken);

            return Results.Created($"/api/users/{created.Id}", created);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("CreateUser")
        .WithSummary("Creates or updates a custom workspace user.");

        group.MapPatch("/{id}/manager", async (
            string id,
            UpdateUserManagerRequest request,
            ClaimsPrincipal principal,
            DeskinationDbContext db,
            RequestUserContext userContext,
            BootstrapOwnerOptions ownerOptions,
            CancellationToken cancellationToken) =>
        {
            var caller = await userContext.ResolveWorkspaceUserAsync(principal, cancellationToken);

            var existing = await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, cancellationToken);
            if (existing is null)
            {
                return Results.NotFound(new { message = $"User '{id}' not found." });
            }

            var isBootstrapOwnerTarget =
                string.Equals(existing.Email, ownerOptions.NormalizedEmail, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(existing.Id, ownerOptions.NormalizedId, StringComparison.OrdinalIgnoreCase);

            if ((existing.Role == Role.Owner || isBootstrapOwnerTarget) && caller.Role != Role.Owner)
            {
                return Results.Json(
                    new { message = "Only a Platform Owner can modify Owner-level accounts." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            string? normalizedManagerId = null;
            if (!string.IsNullOrWhiteSpace(request.ManagerId))
            {
                normalizedManagerId = request.ManagerId.Trim();
                if (string.Equals(normalizedManagerId, existing.Id, StringComparison.Ordinal))
                {
                    return Results.BadRequest(new { message = "A user cannot be assigned as their own manager." });
                }

                var managerExists = await db.Users
                    .AsNoTracking()
                    .AnyAsync(u => u.Id == normalizedManagerId, cancellationToken);
                if (!managerExists)
                {
                    return Results.BadRequest(new { message = $"Manager '{normalizedManagerId}' not found." });
                }
            }

            var updated = existing with { ManagerId = normalizedManagerId };
            db.Users.Update(updated);
            await db.SaveChangesAsync(cancellationToken);

            return Results.Ok(updated);
        })
        .RequireAuthorization(AuthPolicies.AdminOnly)
        .WithName("UpdateUserManager")
        .WithSummary("Assigns or clears a workspace user's reporting manager.");

        group.MapGet("/{id}/stats", async (
            string id,
            DeskinationDbContext db,
            CancellationToken cancellationToken,
            string? referenceDate = null,
            string? month = null,
            string? sinceDate = null) =>
        {
            if (!string.IsNullOrWhiteSpace(sinceDate) &&
                !BookingDomainRules.TryParseIsoDate(sinceDate, out _))
            {
                return Results.BadRequest(new { message = "sinceDate must be a valid YYYY-MM-DD date." });
            }

            var stats = await BookingAnalyticsQueries.ComputeUserStatsAsync(
                db,
                id,
                referenceDate,
                month,
                sinceDate,
                cancellationToken);

            return Results.Ok(stats);
        })
        .WithName("GetUserStats")
        .WithSummary("Computes and returns UserStats for a workspace user.");

        return app;
    }

    private static async Task SaveUserWithDenormalizedSyncAsync(
        DeskinationDbContext db,
        User user,
        User? existing,
        CancellationToken cancellationToken)
    {
        if (existing is not null)
        {
            var nameChanged = !string.Equals(existing.Name, user.Name, StringComparison.Ordinal);
            var emailChanged = !string.Equals(existing.Email, user.Email, StringComparison.Ordinal);
            var departmentChanged = !string.Equals(existing.Department, user.Department, StringComparison.Ordinal);

            db.Users.Update(user);
            await db.SaveChangesAsync(cancellationToken);

            if (nameChanged || emailChanged || departmentChanged)
            {
                await db.Bookings
                    .Where(b => b.UserId == user.Id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(b => b.UserName, user.Name)
                        .SetProperty(b => b.UserEmail, user.Email)
                        .SetProperty(b => b.UserDepartment, user.Department),
                        cancellationToken);
            }

            if (nameChanged)
            {
                await db.Desks
                    .Where(d => d.DesignatedUserId == user.Id)
                    .ExecuteUpdateAsync(setters => setters
                        .SetProperty(d => d.DesignatedUserName, user.Name),
                        cancellationToken);
            }
        }
        else
        {
            db.Users.Add(user);
            await db.SaveChangesAsync(cancellationToken);
        }
    }
}
