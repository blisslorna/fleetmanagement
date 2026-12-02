using System.Net;
using System.Net.Mail;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using FleetLedger.Application.Common;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Infrastructure.Services;

/// <summary>
/// Sends transactional emails via SMTP using .NET SmtpClient.
/// Configure SMTP credentials in appsettings.json under "SmtpSettings".
/// Set SmtpSettings:Enabled = false to suppress all emails in development.
/// </summary>
public class SmtpEmailService : IEmailService
{
    private readonly SmtpSettings _settings;
    private readonly ILogger<SmtpEmailService> _logger;

    public SmtpEmailService(IOptions<SmtpSettings> settings, ILogger<SmtpEmailService> logger)
    {
        _settings = settings.Value;
        _logger = logger;
    }

    public async Task SendAsync(string toAddress, string toName, string subject, string htmlBody)
    {
        if (!_settings.Enabled)
        {
            _logger.LogInformation("[Email suppressed - SmtpSettings:Enabled=false] To: {To} | Subject: {Subject}", toAddress, subject);
            return;
        }

        try
        {
            using var client = new SmtpClient(_settings.Host, _settings.Port)
            {
                EnableSsl = _settings.EnableSsl,
                Credentials = new NetworkCredential(_settings.Username, _settings.Password)
            };

            using var msg = new MailMessage
            {
                From = new MailAddress(_settings.FromAddress, _settings.FromName),
                Subject = subject,
                Body = htmlBody,
                IsBodyHtml = true
            };
            msg.To.Add(new MailAddress(toAddress, toName));

            await client.SendMailAsync(msg);
            _logger.LogInformation("Email sent successfully to {To}: {Subject}", toAddress, subject);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to send email to {To}: {Subject}", toAddress, subject);
            throw;
        }
    }

    public Task SendDocumentExpiryAlertAsync(string toAddress, string toName, string vehicleReg, string documentType, int daysRemaining)
    {
        var urgency = daysRemaining <= 7 ? "URGENT: " : daysRemaining <= 14 ? "Warning: " : "";
        var subject = $"{urgency}Document Expiry Alert — {vehicleReg} {documentType}";
        var html = $"""
            <h2 style="color:#EF4444;">📋 Document Expiry Alert</h2>
            <p>Dear {toName},</p>
            <p>The <strong>{documentType}</strong> for vehicle <strong>{vehicleReg}</strong> 
            will expire in <strong style="color:{(daysRemaining <= 7 ? "#EF4444" : "#F59E0B")}">{daysRemaining} day(s)</strong>.</p>
            <p>Please renew immediately to avoid compliance issues.</p>
            <hr><small>FleetLedger — Track Every Payment</small>
            """;
        return SendAsync(toAddress, toName, subject, html);
    }

    public Task SendOutstandingRemittanceAlertAsync(string toAddress, string toName, string vehicleReg, decimal outstanding, DateTime date)
    {
        var subject = $"Outstanding Remittance — {vehicleReg} on {date:dd/MM/yyyy}";
        var html = $"""
            <h2 style="color:#F59E0B;">💰 Outstanding Remittance</h2>
            <p>Dear {toName},</p>
            <p>Vehicle <strong>{vehicleReg}</strong> has an outstanding remittance of 
            <strong style="color:#EF4444;">KES {outstanding:N2}</strong> for <strong>{date:dddd, MMMM d yyyy}</strong>.</p>
            <p>Please follow up with the driver to collect the outstanding amount.</p>
            <hr><small>FleetLedger — Track Every Payment</small>
            """;
        return SendAsync(toAddress, toName, subject, html);
    }

    public Task SendUserInviteAsync(string toAddress, string fullName, string temporaryPassword)
    {
        const string subject = "Welcome to FleetLedger — Your Account Details";
        var html = $"""
            <h2>🚐 Welcome to FleetLedger</h2>
            <p>Hi {fullName},</p>
            <p>Your FleetLedger account has been created. Use the credentials below to log in:</p>
            <p><strong>Email:</strong> {toAddress}<br>
            <strong>Temporary Password:</strong> <code style="background:#f3f4f6;padding:4px 8px;border-radius:4px;">{temporaryPassword}</code></p>
            <p>Please change your password immediately after logging in.</p>
            <hr><small>FleetLedger — Track Every Payment</small>
            """;
        return SendAsync(toAddress, fullName, subject, html);
    }

    public Task SendPasswordResetAsync(string toAddress, string fullName, string resetCode)
    {
        const string subject = "FleetLedger — Password Reset Code";
        var html = $"""
            <h2>🔐 Password Reset</h2>
            <p>Hi {fullName},</p>
            <p>Your password reset code is:</p>
            <p style="font-size:2rem;letter-spacing:8px;font-weight:bold;color:#6366F1;">{resetCode}</p>
            <p>This code expires in 15 minutes. If you did not request a reset, ignore this email.</p>
            <hr><small>FleetLedger — Track Every Payment</small>
            """;
        return SendAsync(toAddress, fullName, subject, html);
    }
}
