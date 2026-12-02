using System.Threading.Tasks;
using FleetLedger.Application.DTOs;
using FleetLedger.Domain.Common;

namespace FleetLedger.Application.Interfaces;

public interface IAuthService
{
    Task<bool> IsFirstRunAsync();
    Task<Result<OwnerDto>> InitializeOwnerAsync(CreateOwnerDto dto);
    Task<Result<OwnerDto>> LoginAsync(LoginDto dto);
    Task<Result> ChangePasswordAsync(int ownerId, string currentPassword, string newPassword);
    Task<Result> ForgotPasswordAsync(string email);
    Task<Result> VerifyResetCodeAsync(string email, string code);
    Task<Result> ResetPasswordAsync(string email, string code, string newPassword);
}
