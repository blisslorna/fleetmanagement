using System;
using System.Net.Http;
using System.Net.Mail;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Configuration;
using FleetLedger.Application.Interfaces;

namespace FleetLedger.Infrastructure.Services;

public class DigestNotificationSender(IConfiguration configuration, IAppLogger logger) : IDigestNotificationSender
{
    private readonly IConfiguration _configuration = configuration;
    private readonly IAppLogger _logger = logger;

    public async Task<string> SendDigestAsync(DailyDigestDto digest, CancellationToken cancellationToken = default)
    {
        var channels = new System.Collections.Generic.List<string> { "InApp" };
        string jsonPayload = JsonSerializer.Serialize(digest, new JsonSerializerOptions { WriteIndented = true });

        // 1. Optional SMTP Email delivery
        var smtpEnabled = bool.TryParse(_configuration["SmtpSettings:Enabled"], out var parsedEnabled) && parsedEnabled;
        var toEmail = _configuration["SmtpSettings:OwnerEmail"] ?? _configuration["SmtpSettings:Username"];
        if (smtpEnabled && !string.IsNullOrWhiteSpace(toEmail))
        {
            try
            {
                var host = _configuration["SmtpSettings:Host"] ?? "smtp.gmail.com";
                var port = int.TryParse(_configuration["SmtpSettings:Port"], out var parsedPort) ? parsedPort : 587;
                var enableSsl = !bool.TryParse(_configuration["SmtpSettings:EnableSsl"], out var parsedSsl) || parsedSsl;
                var user = _configuration["SmtpSettings:Username"];
                var pass = _configuration["SmtpSettings:Password"];
                var from = _configuration["SmtpSettings:FromAddress"] ?? "noreply@fleetledger.app";

                using var client = new SmtpClient(host, port)
                {
                    EnableSsl = enableSsl,
                    Credentials = !string.IsNullOrWhiteSpace(user) ? new NetworkCredential(user, pass) : CredentialCache.DefaultNetworkCredentials
                };
                using var msg = new MailMessage(from, toEmail!)
                {
                    Subject = $"FleetLedger Daily Owner Digest — {digest.Date:yyyy-MM-dd}",
                    Body = $"Expected: KES {digest.TotalExpected:N2}\nCollected: KES {digest.TotalCollected:N2} ({digest.CollectionRatePct:N1}%)\nCash: KES {digest.CashCollected:N2} | M-Pesa: KES {digest.MpesaCollected:N2} | Bank: KES {digest.BankCollected:N2}\nPending Review: {digest.PendingReviewCount} (KES {digest.PendingReviewAmount:N2})\nShortfall Vehicles: {digest.ShortfallVehicles.Count}\nGrounded Vehicles: {digest.GroundedVehicles.Count}\nCompliance Expiring <=7d: {digest.ExpiringCompliance7Days.Count}"
                };
                await client.SendMailAsync(msg, cancellationToken);
                channels.Add("Email");
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to send Daily Digest email.", ex, "DailyDigest", "Email");
            }
        }

        // 2. Optional Webhook / WhatsApp-ready JSON delivery
        var webhookUrl = _configuration["DigestSettings:WebhookUrl"];
        if (!string.IsNullOrWhiteSpace(webhookUrl))
        {
            try
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                using var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");
                var resp = await http.PostAsync(webhookUrl, content, cancellationToken);
                if (resp.IsSuccessStatusCode) channels.Add("Webhook");
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to post Daily Digest webhook.", ex, "DailyDigest", "Webhook");
            }
        }

        return string.Join("+", channels);
    }
}
