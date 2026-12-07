using ErrorOr;
using PipelineBuilder.Application.Contracts;

namespace PipelineBuilder.Application.Interfaces;

public interface IAccountGateway
{
    Task<AccountSession?> SignIn(string email, string password, CancellationToken ct);
    Task<AccountSession?> GetSession(string userId, CancellationToken ct);
    Task SignOut();
    Task<ErrorOr<bool>> ChangePassword(string userId, string currentPassword, string newPassword, CancellationToken ct);
    Task SendPasswordReset(string email, CancellationToken ct);
    Task<ErrorOr<bool>> ResetPassword(string email, string token, string newPassword, CancellationToken ct);
    Task<ErrorOr<bool>> ResetPasswordByAdmin(string email, string newPassword, CancellationToken ct);
    Task<ErrorOr<bool>> ConfirmEmail(string email, string token, CancellationToken ct);
    Task<AccountIdentity?> AuthenticateBasic(string email, string password, CancellationToken ct);
    Task<AccountRecord[]> GetUsers(CancellationToken ct);
    Task<ErrorOr<AccountRecord>> CreateUser(string email, string password, string role, CancellationToken ct);
    Task<ErrorOr<bool>> DeleteUser(Guid userId, Guid currentUserId, CancellationToken ct);
    Task<ErrorOr<AccountRecord>> CreateInitialAdmin(string email, string password, CancellationToken ct);
}
