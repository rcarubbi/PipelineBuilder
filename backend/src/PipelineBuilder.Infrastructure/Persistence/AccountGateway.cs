using ErrorOr;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using System.Net;
using PipelineBuilder.Application.Contracts;
using PipelineBuilder.Application.Interfaces;
using PipelineBuilder.Infrastructure.Email;
using PipelineBuilder.Infrastructure.Settings;

namespace PipelineBuilder.Infrastructure.Persistence;

internal sealed class AccountGateway(
    PipelineDbContext db,
    UserManager<PipelineUser> users,
    SignInManager<PipelineUser> signIn,
    RoleManager<IdentityRole<Guid>> roles,
    IOptions<EmailOptions> emailOptions,
    IEmailRenderer emails) : IAccountGateway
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

    public async Task<AccountIdentity?> AuthenticateBasic(string email, string password, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return null;
        var result = await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true);
        return result.Succeeded
            ? new AccountIdentity(user.Id, user.Email ?? "", (await users.GetRolesAsync(user)).ToArray())
            : null;
    }

    public async Task SendPasswordReset(string email, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user?.Email is null) return;

        var token = WebUtility.UrlEncode(await users.GeneratePasswordResetTokenAsync(user));
        var baseUrl = emailOptions.Value.FrontendUrl;
        if (string.IsNullOrWhiteSpace(baseUrl)) throw new InvalidOperationException("Configure Email:FrontendUrl.");
        var link = $"{baseUrl.TrimEnd('/')}/reset?email={Uri.EscapeDataString(user.Email)}&token={token}";
        await QueueEmail(user.Email, EmailKind.PasswordReset, link, ct);
    }

    public async Task<ErrorOr<bool>> ConfirmEmail(string email, string token, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return Error.Validation(AccountErrorCodes.Activation, "This activation link is invalid or expired.");
        var result = await users.ConfirmEmailAsync(user, token);
        if (result.Succeeded) return true;
        return result.Errors.Select(error => Error.Validation(AccountErrorCodes.Activation, error.Description)).ToList();
    }

    public async Task<ErrorOr<bool>> ResetPassword(string email, string token, string newPassword, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return Error.Validation(AccountErrorCodes.Reset, "The reset link is invalid or expired.");
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
            return result.Errors.Select(error => Error.Validation(AccountErrorCodes.Reset, error.Description)).ToList();
        return true;
    }

    public async Task<ErrorOr<bool>> ResetPasswordByAdmin(string email, string newPassword, CancellationToken ct)
    {
        await db.Initialize(ct);
        var user = await users.FindByEmailAsync(email.Trim());
        if (user is null) return Error.NotFound(AccountErrorCodes.NotFound, "No account exists with that email.");
        var token = await users.GeneratePasswordResetTokenAsync(user);
        var result = await users.ResetPasswordAsync(user, token, newPassword);
        if (!result.Succeeded)
            return result.Errors.Select(error => Error.Validation(AccountErrorCodes.Password, error.Description)).ToList();
        return true;
    }

    public async Task<ErrorOr<bool>> ChangePassword(
        string userId, string currentPassword, string newPassword, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Guid.TryParse(userId, out var id))
            return Error.NotFound(AccountErrorCodes.NotFound, "Account was not found.");
        var user = await users.FindByIdAsync(id.ToString());
        if (user is null) return Error.NotFound(AccountErrorCodes.NotFound, "Account was not found.");

        var result = await users.ChangePasswordAsync(user, currentPassword, newPassword);
        if (!result.Succeeded)
            return result.Errors.Select(error => Error.Validation(AccountErrorCodes.Password, error.Description)).ToList();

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
            return Error.Validation(AccountErrorCodes.Role, "Choose a supported role.");
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (role == PipelineRoles.Admin) await LockAdministratorMembership(ct);
        foreach (var requiredRole in PipelineRoles.All)
            if (!await roles.RoleExistsAsync(requiredRole))
            {
                var createdRole = await roles.CreateAsync(new IdentityRole<Guid>(requiredRole));
                if (!createdRole.Succeeded)
                    return createdRole.Errors.Select(error => Error.Failure(AccountErrorCodes.RoleSetup, error.Description)).ToList();
            }

        var user = new PipelineUser { UserName = email.Trim(), Email = email.Trim() };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
            return created.Errors.Select(error => Error.Validation(AccountErrorCodes.Invalid, error.Description)).ToList();
        var assigned = await users.AddToRoleAsync(user, role);
        if (!assigned.Succeeded)
            return assigned.Errors.Select(error => Error.Failure(AccountErrorCodes.RoleAssignment, error.Description)).ToList();
        var activationEmailQueued = await QueueEmailConfirmation(user, ct);
        await transaction.CommitAsync(ct);
        return (await Map(user)) with { ActivationEmailQueued = activationEmailQueued };
    }

    public async Task<ErrorOr<bool>> DeleteUser(Guid userId, Guid currentUserId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (userId == currentUserId)
            return Error.Conflict(AccountErrorCodes.DeleteSelf, "You cannot delete your own account.");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAdministratorMembership(ct);
        var user = await users.FindByIdAsync(userId.ToString());
        if (user is null) return Error.NotFound(AccountErrorCodes.NotFound, "Account was not found.");

        if (await users.IsInRoleAsync(user, PipelineRoles.Admin) &&
            (await users.GetUsersInRoleAsync(PipelineRoles.Admin)).Count <= 1)
            return Error.Conflict(AccountErrorCodes.LastAdministrator, "The last administrator account cannot be deleted.");

        var result = await users.DeleteAsync(user);
        if (!result.Succeeded)
            return result.Errors.Select(error => Error.Failure(AccountErrorCodes.Delete, error.Description)).ToList();
        await transaction.CommitAsync(ct);
        return true;
    }

    public async Task<ErrorOr<AccountRecord>> CreateInitialAdmin(string email, string password, CancellationToken ct)
    {
        await db.Initialize(ct);
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await LockAdministratorMembership(ct);
        if (await users.Users.AnyAsync(ct))
            return Error.Conflict(AccountErrorCodes.InitialAdminExists, "An account already exists. Sign in as an administrator to create more users.");

        foreach (var role in PipelineRoles.All)
            if (!await roles.RoleExistsAsync(role))
            {
                var createdRole = await roles.CreateAsync(new IdentityRole<Guid>(role));
                if (!createdRole.Succeeded)
                    return createdRole.Errors.Select(error => Error.Failure(AccountErrorCodes.RoleSetup, error.Description)).ToList();
            }

        var user = new PipelineUser { UserName = email.Trim(), Email = email.Trim(), EmailConfirmed = true };
        var created = await users.CreateAsync(user, password);
        if (!created.Succeeded)
            return created.Errors.Select(error => Error.Validation(AccountErrorCodes.Invalid, error.Description)).ToList();
        var assigned = await users.AddToRoleAsync(user, PipelineRoles.Admin);
        if (!assigned.Succeeded)
        {
            await users.DeleteAsync(user);
            return Error.Failure(AccountErrorCodes.RoleAssignment, "Could not assign the administrator role.");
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
        var baseUrl = emailOptions.Value.FrontendUrl;
        if (string.IsNullOrWhiteSpace(baseUrl)) throw new InvalidOperationException("Configure Email:FrontendUrl.");
        var link = $"{baseUrl.TrimEnd('/')}/activate?email={Uri.EscapeDataString(user.Email)}&token={token}";
        await QueueEmail(user.Email, EmailKind.AccountActivation, link, ct);
        return true;
    }

    private async Task QueueEmail(string to, EmailKind kind, string link, CancellationToken ct)
    {
        var email = emails.Render(kind, new Dictionary<string, object> { ["link"] = link });
        db.EmailOutbox.Add(new EmailOutboxEntity
        {
            Id = Guid.NewGuid(),
            To = to,
            Subject = email.Subject,
            Body = email.Text,
            HtmlBody = email.Html,
            CreatedAt = DateTimeOffset.UtcNow,
            NextAttemptAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);
    }
}
