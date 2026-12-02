namespace FleetLedger.Application.Interfaces;

/// <summary>Service for sending transactional emails to fleet owners and users.</summary>
public interface IEmailService
{
    Task SendAsync(string toAddress, string toName, string subject, string htmlBody);
    Task SendDocumentExpiryAlertAsync(string toAddress, string toName, string vehicleReg, string documentType, int daysRemaining);
    Task SendOutstandingRemittanceAlertAsync(string toAddress, string toName, string vehicleReg, decimal outstanding, DateTime date);
    Task SendUserInviteAsync(string toAddress, string fullName, string temporaryPassword);
    Task SendPasswordResetAsync(string toAddress, string fullName, string resetCode);
}
