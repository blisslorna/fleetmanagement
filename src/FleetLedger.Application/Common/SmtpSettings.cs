namespace FleetLedger.Application.Common;

/// <summary>Configuration for SMTP email sending. Bind from appsettings under "SmtpSettings".</summary>
public class SmtpSettings
{
    public string Host { get; set; } = string.Empty;
    public int Port { get; set; } = 587;
    public bool EnableSsl { get; set; } = true;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    public string FromAddress { get; set; } = "noreply@fleetledger.app";
    public string FromName { get; set; } = "FleetLedger";
    public bool Enabled { get; set; } = false;
}
