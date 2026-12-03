using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Security.Claims;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;

namespace PipelineBuilder.Infrastructure.Persistence;

internal sealed class LocalAccountService(
    PipelineDbContext db,
    UserManager<PipelineUser> users,
    SignInManager<PipelineUser> signIn,
    RoleManager<IdentityRole<Guid>> roles,
    IConfiguration configuration) : IAccountService
{
    private const int AdministratorMembershipLockId = 34983271;

    public async Task<AccountSession?> SignIn(string email, string password, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return null;
        var result = await signIn.PasswordSignInAsync(user, password, isPersistent: false, lockoutOnFailure: true);
        return result.Succeeded
            ? new AccountSession(true, user.Email, (await users.GetRolesAsync(user)).ToArray())
            : null;
    }

    public async Task<AccountSession?> GetSession(string userId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParse(userId, out var id)) return null;
        var user = await users.FindByIdAsync(id.ToString());
        return user is null ? null : new AccountSession(true, user.Email, (await users.GetRolesAsync(user)).ToArray());
    }

    public Task SignOut() => signIn.SignOutAsync();

    public async Task<ClaimsPrincipal?> AuthenticateBasic(string email, string password)
    {
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return null;
        var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        return result.Succeeded ? await signIn.ClaimsFactory.CreateAsync(user) : null;
    }

    public async Task SendPasswordReset(string email, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user?.Email is null) return;

        var token = WebUtility.UrlEncode(await users.GeneratePasswordResetTokenAsync(user));
        var baseUrl = configuration["Email:FrontendUrl"] ?? throw new InvalidOperationException("Configure Email:FrontendUrl.");
        var link = $"{baseUrl.TrimEnd('/')}/?page=reset&email={Uri.EscapeDataString(user.Email)}&token={token}";
        await QueueEmail(user.Email, "Reset your Pipeline Builder password",
            $"Use this one-time link to reset your password:\n\n{link}\n\nIf you did not request this, ignore this email.",
            ct);
    }

    public async Task<ErrorOr<bool>> ConfirmEmail(string email, string token, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return Error.Validation("Account.Activation", "This activation link is invalid or expired.");
        var result = await users.ConfirmEmailAsync(user, token);
        if (result.Succeeded) return true;
        return result.Errors.Select(error => Error.Validation("Account.Activation", error.Description)).ToList();
    }

    public async Task<ErrorOr<bool>> ResetPassword(string email, string token, string newPassword, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return Error.Validation("Account.Reset", "The reset link is invalid or expired.");
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
            return result.Errors.Select(error => Error.Validation("Account.Reset", error.Description)).ToList();
        return true;
    }

    public async Task<ErrorOr<bool>> ChangePassword(
        string userId, string currentPassword, string newPassword, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParse(userId, out var id))
            return Error.NotFound("Account.NotFound", "Account was not found.");
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null) return Error.NotFound("Account.NotFound", "Account was not found.");

        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded)
            return result.Errors.Select(error => Error.Validation("Account.Password", error.Description)).ToList();

        await signIn.RefreshSignInAsync(user);
        return true;
    }

    public async Task<AccountRecord[]> GetUsers(CancellationToken ct)
    {
        var result = new List<AccountRecord>();
        foreach (var user in await users.Users.OrderBy(user => user.Email).ToArrayAsync(ct))
            result.Add(await Map(user));
        return result.ToArray();
    }

    public async Task<ErrorOr<AccountRecord>> CreateUser(string email, string password, string role, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!PipelineRoles.All.Contains(role, StringComparer.Ordinal))
            return Error.Validation("Account.Role", "Choose a supported role.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (role == PipelineRoles.Admin) await LockAdministratorMembership(ct);
        foreach (var requiredRole in PipelineRoles.All)
            if (!await roles.RoleExistsAsync(requiredRole))
            {
                var createdRole = await roles.CreateAsync(new IdentityRole<Guid>(requiredRole));
                if (!createdRole.Succeeded)
                    return createdRole.Errors.Select(error => Error.Failure("Account.RoleSetup", error.Description)).ToList();
            }

        var user = new PipelineUser { UserName = email.Trim(), Email = email.Trim() };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
            return created.Errors.Select(error => Error.Validation("Account.Invalid", error.Description)).ToList();
        var assigned = await users.AddToRoleAsync(user, role);
        if (!assigned.Succeeded)
            return assigned.Errors.Select(error => Error.Failure("Account.RoleAssignment", error.Description)).ToList();
        var activationEmailQueued = await QueueEmailConfirmation(user, ct);
        await transaction.CommitAsync(ct);
        return (await Map(user)) with { ActivationEmailQueued = activationEmailQueued };
    }

    public async Task<ErrorOr<bool>> DeleteUser(Guid userId, Guid currentUserId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (userId == currentUserId)
            return Error.Conflict("Account.DeleteSelf", "You cannot delete your own account.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAdministratorMembership(ct);
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return Error.NotFound("Account.NotFound", "Account was not found.");

        if (await users.IsInRoleAsync(user, PipelineRoles.Admin) &&
            (await users.GetUsersInRoleAsync(PipelineRoles.Admin)).Count <= 1)
            return Error.Conflict("Account.LastAdministrator", "The last administrator account cannot be deleted.");

        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
            return result.Errors.Select(error => Error.Failure("Account.Delete", error.Description)).ToList();
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<ErrorOr<AccountRecord>> CreateInitialAdmin(string email, string password, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAdministratorMembership(ct);
        if (await users.Users.AnyAsync(ct))
            return Error.Conflict("Account.InitialAdminExists", "An account already exists. Sign in as an administrator to create more users.");

        foreach (var role in PipelineRoles.All)
            if (!await roles.RoleExistsAsync(role))
            {
                var createdRole = await roles.CreateAsync(new IdentityRole<Guid>(role));
                if (!createdRole.Succeeded)
                    return createdRole.Errors.Select(error => Error.Failure("Account.RoleSetup", error.Description)).ToList();
            }

        var user = new PipelineUser { UserName = email.Trim(), Email = email.Trim(), EmailConfirmed = true };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
            return created.Errors.Select(error => Error.Validation("Account.Invalid", error.Description)).ToList();
        var assigned = await users.AddToRoleAsync(user, PipelineRoles.Admin);
        if (!assigned.Succeeded)
        {
            await users.DeleteAsync(user);
            return Error.Failure("Account.RoleAssignment", "Could not assign the administrator role.");
        }
        await transaction.CommitAsync(ct);
        return await Map(user);
    }

    private async Task<AccountRecord> Map(PipelineUser user) =>
        new(user.Id, user.Email ?? "", (await users.GetRolesAsync(user)).ToArray(), user.LockoutEnd, user.EmailConfirmed);

    private Task LockAdministratorMembership(CancellationToken ct) =>
        db.Database.ExecuteSqlRawAsync("SELECT pg_advisory_xact_lock({0})", [AdministratorMembershipLockId], ct);

    private async Task<bool> QueueEmailConfirmation(PipelineUser user, CancellationToken ct)
    {
        if (user.Email is null) return false;
        var token = WebUtility.UrlEncode(await users.GenerateEmailConfirmationTokenAsync(user));
        var baseUrl = configuration["Email:FrontendUrl"] ?? throw new InvalidOperationException("Configure Email:FrontendUrl.");
        var link = $"{baseUrl.TrimEnd('/')}/?page=activate&email={Uri.EscapeDataString(user.Email)}&token={token}";
        await QueueEmail(user.Email, "Activate your Pipeline Builder account",
            $"Activate your account using this one-time link:\n\n{link}\n\nIf you were not expecting this email, ignore it.", ct);
        return true;
    }

    private async Task QueueEmail(string to, string subject, string body, CancellationToken ct)
    {
        db.EmailOutbox.Add(new EmailOutboxEntity
        {
            Id = Guid.NewGuid(),
            To = to,
            Subject = subject,
            Body = body,
            CreatedAt = DateTimeOffset.UtcNow,
            NextAttemptAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}
