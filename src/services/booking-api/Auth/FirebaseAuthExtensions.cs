using System.Security.Claims;
using BookingApi.Data;
using BookingApi.Models;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;

namespace BookingApi.Auth;

public static class AuthPolicies
{
    public const string EmployeeOrAdmin = "EmployeeOrAdmin";
    public const string ManagerOrAdmin = "ManagerOrAdmin";
    public const string AdminOnly = "AdminOnly";
    public const string OwnerOnly = "OwnerOnly";
}

public sealed class FirebaseAuthOptions
{
    public const string SectionName = "Firebase";
    public const string DefaultProjectId = "officewho-53cec";

    public string ProjectId { get; init; } = DefaultProjectId;
    public string Authority => $"https://securetoken.google.com/{ProjectId}";
    public string Audience => ProjectId;
}

public sealed class BootstrapOwnerOptions
{
    public const string SectionName = "BootstrapOwner";
    public const string DefaultEmail = "srafferty89@gmail.com";
    public const string DefaultId = "usr-owner-sean";
    public const string DefaultName = "Sean Rafferty";
    public const string DefaultDepartment = "Platform & Executive Leadership";
    public const string DefaultJobTitle = "Platform Owner";
    public const string DefaultAvatarColor = "bg-slate-900";

    public string Email { get; init; } = DefaultEmail;
    public string Id { get; init; } = DefaultId;
    public string Name { get; init; } = DefaultName;
    public string Department { get; init; } = DefaultDepartment;
    public string JobTitle { get; init; } = DefaultJobTitle;
    public string AvatarColor { get; init; } = DefaultAvatarColor;

    public string NormalizedEmail => Email.Trim().ToLowerInvariant();
    public string NormalizedId => Id.Trim();

    public static BootstrapOwnerOptions FromConfiguration(IConfiguration configuration)
    {
        var section = configuration.GetSection(SectionName);
        return new BootstrapOwnerOptions
        {
            Email = !string.IsNullOrWhiteSpace(section["Email"])
                ? section["Email"]!.Trim().ToLowerInvariant()
                : DefaultEmail,
            Id = !string.IsNullOrWhiteSpace(section["Id"])
                ? section["Id"]!.Trim()
                : DefaultId,
            Name = !string.IsNullOrWhiteSpace(section["Name"])
                ? section["Name"]!.Trim()
                : DefaultName,
            Department = !string.IsNullOrWhiteSpace(section["Department"])
                ? section["Department"]!.Trim()
                : DefaultDepartment,
            JobTitle = !string.IsNullOrWhiteSpace(section["JobTitle"])
                ? section["JobTitle"]!.Trim()
                : DefaultJobTitle,
            AvatarColor = !string.IsNullOrWhiteSpace(section["AvatarColor"])
                ? section["AvatarColor"]!.Trim()
                : DefaultAvatarColor
        };
    }
}

public sealed record AuthenticatedUserResponse(
    string FirebaseUid,
    string? Email,
    string DisplayName,
    Role Role,
    User Profile
);

public sealed record BootstrapAccountDefinition(
    string Id,
    string Name,
    string Email,
    Role Role,
    string Department,
    string JobTitle,
    string AvatarColor
);

public static class FirebaseAuthExtensions
{
    private const string DefaultAdminEmail = "elena.rostova@acme-corp.internal";

    public static IReadOnlyList<BootstrapAccountDefinition> BootstrapTestAccounts { get; } =
    [
        new(
            Id: "usr-test-user",
            Name: "Test User",
            Email: "testuser@email.com",
            Role: Role.Employee,
            Department: "QA & Testing",
            JobTitle: "Staff Member",
            AvatarColor: "bg-indigo-600"
        ),
        new(
            Id: "usr-test-manager",
            Name: "Test Manager",
            Email: "testmanager@email.com",
            Role: Role.Manager,
            Department: "QA & Testing",
            JobTitle: "Team Manager",
            AvatarColor: "bg-rose-600"
        ),
        new(
            Id: "usr-test-admin",
            Name: "Test Admin",
            Email: "testadmin@email.com",
            Role: Role.Admin,
            Department: "QA & Testing",
            JobTitle: "Office Administrator",
            AvatarColor: "bg-blue-700"
        ),
        new(
            Id: "usr-test-owner",
            Name: "Test Owner",
            Email: "testowner@email.com",
            Role: Role.Owner,
            Department: "QA & Testing",
            JobTitle: "Platform Owner",
            AvatarColor: "bg-slate-900"
        )
    ];

    public static Role? TryResolveBootstrapRole(
        string? email,
        BootstrapOwnerOptions? ownerOptions = null)
    {
        var trimmed = email?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return null;
        }

        var configuredOwnerEmail = ownerOptions?.NormalizedEmail ?? BootstrapOwnerOptions.DefaultEmail;
        if (trimmed.Equals(configuredOwnerEmail, StringComparison.OrdinalIgnoreCase))
        {
            return Role.Owner;
        }

        foreach (var account in BootstrapTestAccounts)
        {
            if (trimmed.Equals(account.Email, StringComparison.OrdinalIgnoreCase))
            {
                return account.Role;
            }
        }

        return null;
    }

    public static IServiceCollection AddFirebaseAuthentication(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var firebaseProjectId = configuration["Firebase:ProjectId"]
            ?? FirebaseAuthOptions.DefaultProjectId;

        var options = new FirebaseAuthOptions { ProjectId = firebaseProjectId };
        services.AddSingleton(options);

        var ownerOptions = BootstrapOwnerOptions.FromConfiguration(configuration);
        services.AddSingleton(ownerOptions);

        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer(jwtOptions =>
            {
                jwtOptions.Authority = options.Authority;
                jwtOptions.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = options.Authority,
                    ValidateAudience = true,
                    ValidAudience = options.Audience,
                    ValidateLifetime = true,
                    NameClaimType = "name",
                    RoleClaimType = "role"
                };
            });

        services.AddScoped<RequestUserContext>();
        services.AddScoped<IAuthorizationHandler, ManagerRoleAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, AdminRoleAuthorizationHandler>();
        services.AddScoped<IAuthorizationHandler, OwnerRoleAuthorizationHandler>();

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthPolicies.EmployeeOrAdmin, policy =>
                policy.RequireAuthenticatedUser())
            .AddPolicy(AuthPolicies.ManagerOrAdmin, policy =>
                policy.RequireAuthenticatedUser()
                      .AddRequirements(new ManagerRoleRequirement()))
            .AddPolicy(AuthPolicies.AdminOnly, policy =>
                policy.RequireAuthenticatedUser()
                      .AddRequirements(new AdminRoleRequirement()))
            .AddPolicy(AuthPolicies.OwnerOnly, policy =>
                policy.RequireAuthenticatedUser()
                      .AddRequirements(new OwnerRoleRequirement()));

        return services;
    }

    public static string? GetFirebaseUid(this ClaimsPrincipal principal) =>
        principal.FindFirstValue("user_id")
        ?? principal.FindFirstValue(ClaimTypes.NameIdentifier)
        ?? principal.FindFirstValue("sub");

    public static string? GetEmail(this ClaimsPrincipal principal) =>
        principal.FindFirstValue("email")
        ?? principal.FindFirstValue(ClaimTypes.Email);

    public static string GetDisplayName(this ClaimsPrincipal principal)
    {
        var name = principal.FindFirstValue("name")
            ?? principal.FindFirstValue(ClaimTypes.Name);

        if (!string.IsNullOrWhiteSpace(name))
        {
            return name;
        }

        var email = principal.GetEmail();
        if (!string.IsNullOrWhiteSpace(email))
        {
            var localPart = email.Split('@')[0].Replace('.', ' ').Replace('_', ' ');
            return System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(localPart);
        }

        return "FlexDesk Employee";
    }

    public static bool IsOwnerUser(
        this ClaimsPrincipal principal,
        BootstrapOwnerOptions? ownerOptions = null)
    {
        if (principal.HasClaim("role", "owner") ||
            principal.HasClaim(ClaimTypes.Role, "owner") ||
            principal.HasClaim("owner", "true"))
        {
            return true;
        }

        var email = principal.GetEmail()?.Trim();
        return TryResolveBootstrapRole(email, ownerOptions) == Role.Owner;
    }

    public static bool IsAdminUser(
        this ClaimsPrincipal principal,
        BootstrapOwnerOptions? ownerOptions = null)
    {
        if (principal.IsOwnerUser(ownerOptions))
        {
            return true;
        }

        if (principal.HasClaim("role", "admin") ||
            principal.HasClaim(ClaimTypes.Role, "admin") ||
            principal.HasClaim("admin", "true"))
        {
            return true;
        }

        var email = principal.GetEmail();
        if (!string.IsNullOrWhiteSpace(email) &&
            (email.Equals(DefaultAdminEmail, StringComparison.OrdinalIgnoreCase) ||
             TryResolveBootstrapRole(email, ownerOptions) == Role.Admin))
        {
            return true;
        }

        return false;
    }

    public static bool IsManagerUser(
        this ClaimsPrincipal principal,
        BootstrapOwnerOptions? ownerOptions = null)
    {
        if (principal.IsAdminUser(ownerOptions))
        {
            return true;
        }

        if (principal.HasClaim("role", "manager") ||
            principal.HasClaim(ClaimTypes.Role, "manager") ||
            principal.HasClaim("manager", "true"))
        {
            return true;
        }

        var email = principal.GetEmail();
        return TryResolveBootstrapRole(email, ownerOptions) == Role.Manager;
    }

    public static Role ResolveRole(
        this ClaimsPrincipal principal,
        BootstrapOwnerOptions? ownerOptions = null)
    {
        if (principal.IsOwnerUser(ownerOptions))
        {
            return Role.Owner;
        }

        if (principal.IsAdminUser(ownerOptions))
        {
            return Role.Admin;
        }

        return principal.IsManagerUser(ownerOptions) ? Role.Manager : Role.Employee;
    }

    public static AuthenticatedUserResponse ToAuthenticatedUserResponse(
        this ClaimsPrincipal principal,
        IEnumerable<User>? workspaceUsers = null,
        BootstrapOwnerOptions? ownerOptions = null)
    {
        var uid = principal.GetFirebaseUid() ?? "unknown-uid";
        var email = principal.GetEmail();
        var role = principal.ResolveRole(ownerOptions);
        var candidates = workspaceUsers ?? DeskinationSeeder.InitialUsers;

        var matchedUser = !string.IsNullOrWhiteSpace(email)
            ? candidates.FirstOrDefault(u =>
                u.Email.Equals(email, StringComparison.OrdinalIgnoreCase))
            : candidates.FirstOrDefault(u =>
                u.Id.Equals($"usr-{uid}", StringComparison.OrdinalIgnoreCase) ||
                u.Id.Equals(uid, StringComparison.OrdinalIgnoreCase));

        var effectiveRole = RoleExtensions.MaxRole(role, matchedUser?.Role ?? Role.Employee);

        var profile = matchedUser is not null
            ? matchedUser with { Role = effectiveRole }
            : new User(
                Id: $"usr-{uid}",
                Name: principal.GetDisplayName(),
                Email: (email ?? $"{uid}@firebase.local").Trim().ToLowerInvariant(),
                Role: effectiveRole,
                Department: effectiveRole switch
                {
                    Role.Owner => ownerOptions?.Department ?? BootstrapOwnerOptions.DefaultDepartment,
                    Role.Admin => "Workplace Operations",
                    _ => "General Operations"
                },
                JobTitle: effectiveRole switch
                {
                    Role.Owner => ownerOptions?.JobTitle ?? BootstrapOwnerOptions.DefaultJobTitle,
                    Role.Admin => "Office Administrator",
                    Role.Manager => "People Manager",
                    _ => "Team Member"
                },
                AvatarColor: effectiveRole switch
                {
                    Role.Owner => ownerOptions?.AvatarColor ?? BootstrapOwnerOptions.DefaultAvatarColor,
                    Role.Admin => "bg-blue-700",
                    Role.Manager => "bg-teal-600",
                    _ => "bg-indigo-600"
                }
            );

        return new AuthenticatedUserResponse(
            FirebaseUid: uid,
            Email: email,
            DisplayName: profile.Name,
            Role: effectiveRole,
            Profile: profile
        );
    }

    public static IReadOnlyList<string> BuildCandidateUserIds(string uid)
    {
        var trimmed = uid.Trim();
        if (string.IsNullOrWhiteSpace(trimmed) ||
            string.Equals(trimmed, "unknown-uid", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var prefixed = $"usr-{trimmed}";
        var prefixedLower = prefixed.ToLowerInvariant();
        var lower = trimmed.ToLowerInvariant();

        return new[] { prefixed, trimmed, prefixedLower, lower }
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    public static async Task<User?> FindUserByEmailOrIdsAsync(
        DeskinationDbContext db,
        string? email,
        IReadOnlyList<string> candidateIds,
        CancellationToken cancellationToken = default)
    {
        User? matchedUser = null;

        if (!string.IsNullOrWhiteSpace(email))
        {
            var normalizedEmail = email.Trim().ToLowerInvariant();
            matchedUser = await db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Email == normalizedEmail, cancellationToken);
        }

        if (matchedUser is not null || candidateIds.Count == 0)
        {
            return matchedUser;
        }

        var distinctIds = candidateIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (distinctIds.Length == 0)
        {
            return null;
        }

        if (distinctIds.Length == 1)
        {
            var targetId = distinctIds[0];
            return await db.Users
                .AsNoTracking()
                .FirstOrDefaultAsync(u => u.Id == targetId, cancellationToken);
        }

        return await db.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => distinctIds.Contains(u.Id), cancellationToken);
    }

    public static async Task<AuthenticatedUserResponse> ResolveAuthenticatedUserAsync(
        this ClaimsPrincipal principal,
        DeskinationDbContext db,
        BootstrapOwnerOptions? ownerOptions = null,
        CancellationToken cancellationToken = default)
    {
        var uid = (principal.GetFirebaseUid() ?? "unknown-uid").Trim();
        var email = principal.GetEmail()?.Trim();
        var candidateIds = BuildCandidateUserIds(uid);

        var matchedUser = await FindUserByEmailOrIdsAsync(db, email, candidateIds, cancellationToken);

        return principal.ToAuthenticatedUserResponse(
            matchedUser is not null ? [matchedUser] : [],
            ownerOptions);
    }

    public static async Task<User> ResolveWorkspaceUserAsync(
        this ClaimsPrincipal principal,
        DeskinationDbContext db,
        BootstrapOwnerOptions? ownerOptions = null,
        CancellationToken cancellationToken = default)
    {
        var resolved = await principal.ResolveAuthenticatedUserAsync(db, ownerOptions, cancellationToken);
        return resolved.Profile;
    }
}

public sealed class RequestUserContext(
    DeskinationDbContext db,
    BootstrapOwnerOptions? ownerOptions = null)
{
    private (string Uid, string? NormalizedEmail)? _cacheKey;
    private AuthenticatedUserResponse? _cachedUser;

    public async Task<AuthenticatedUserResponse> ResolveAuthenticatedUserAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        var uid = (principal.GetFirebaseUid() ?? "unknown-uid").Trim();
        var email = principal.GetEmail()?.Trim();
        var normalizedEmail = !string.IsNullOrWhiteSpace(email) ? email.ToLowerInvariant() : null;
        var key = (uid, normalizedEmail);

        if (_cachedUser is not null && _cacheKey == key)
        {
            return _cachedUser;
        }

        var resolved = await principal.ResolveAuthenticatedUserAsync(db, ownerOptions, cancellationToken);
        _cacheKey = key;
        _cachedUser = resolved;
        return resolved;
    }

    public async Task<User> ResolveWorkspaceUserAsync(
        ClaimsPrincipal principal,
        CancellationToken cancellationToken = default)
    {
        var resolved = await ResolveAuthenticatedUserAsync(principal, cancellationToken);
        return resolved.Profile;
    }
}

public sealed class ManagerRoleRequirement : IAuthorizationRequirement;

public sealed class ManagerRoleAuthorizationHandler(IServiceProvider serviceProvider)
    : AuthorizationHandler<ManagerRoleRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        ManagerRoleRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var ownerOptions = serviceProvider.GetService<BootstrapOwnerOptions>();
        if (context.User.IsManagerUser(ownerOptions))
        {
            context.Succeed(requirement);
            return;
        }

        var userContext = serviceProvider.GetService<RequestUserContext>();
        if (userContext is not null)
        {
            var resolved = await userContext.ResolveAuthenticatedUserAsync(context.User);
            if (resolved.Role.HasManagerPrivileges())
            {
                context.Succeed(requirement);
            }

            return;
        }

        var db = serviceProvider.GetService<DeskinationDbContext>();
        if (db is not null)
        {
            var resolved = await context.User.ResolveAuthenticatedUserAsync(db, ownerOptions);
            if (resolved.Role.HasManagerPrivileges())
            {
                context.Succeed(requirement);
            }
        }
    }
}

public sealed class AdminRoleRequirement : IAuthorizationRequirement;

public sealed class AdminRoleAuthorizationHandler(IServiceProvider serviceProvider)
    : AuthorizationHandler<AdminRoleRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AdminRoleRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var ownerOptions = serviceProvider.GetService<BootstrapOwnerOptions>();
        if (context.User.IsAdminUser(ownerOptions))
        {
            context.Succeed(requirement);
            return;
        }

        var userContext = serviceProvider.GetService<RequestUserContext>();
        if (userContext is not null)
        {
            var resolved = await userContext.ResolveAuthenticatedUserAsync(context.User);
            if (resolved.Role.HasAdminPrivileges())
            {
                context.Succeed(requirement);
            }

            return;
        }

        var db = serviceProvider.GetService<DeskinationDbContext>();
        if (db is not null)
        {
            var resolved = await context.User.ResolveAuthenticatedUserAsync(db, ownerOptions);
            if (resolved.Role.HasAdminPrivileges())
            {
                context.Succeed(requirement);
            }
        }
    }
}

public sealed class OwnerRoleRequirement : IAuthorizationRequirement;

public sealed class OwnerRoleAuthorizationHandler(IServiceProvider serviceProvider)
    : AuthorizationHandler<OwnerRoleRequirement>
{
    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        OwnerRoleRequirement requirement)
    {
        if (context.User.Identity?.IsAuthenticated != true)
        {
            return;
        }

        var ownerOptions = serviceProvider.GetService<BootstrapOwnerOptions>();
        if (context.User.IsOwnerUser(ownerOptions))
        {
            context.Succeed(requirement);
            return;
        }

        var userContext = serviceProvider.GetService<RequestUserContext>();
        if (userContext is not null)
        {
            var resolved = await userContext.ResolveAuthenticatedUserAsync(context.User);
            if (resolved.Role == Role.Owner)
            {
                context.Succeed(requirement);
            }

            return;
        }

        var db = serviceProvider.GetService<DeskinationDbContext>();
        if (db is not null)
        {
            var resolved = await context.User.ResolveAuthenticatedUserAsync(db, ownerOptions);
            if (resolved.Role == Role.Owner)
            {
                context.Succeed(requirement);
            }
        }
    }
}
