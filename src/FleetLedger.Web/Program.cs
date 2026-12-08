using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using FleetLedger.Application.Common;
using FleetLedger.Application.Interfaces;
using FleetLedger.Infrastructure;
using FleetLedger.Infrastructure.Data;
using FleetLedger.Infrastructure.Services;
using FleetLedger.Web.Hubs;
using FleetLedger.Web.Services;

var builder = WebApplication.CreateBuilder(args);

// Add infrastructure services (DbContext, domain services, security, backup, logging)
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddScoped<IDigestNotificationSender, DigestNotificationSender>();

// Add server background backup hosted service
builder.Services.AddHostedService<BackupHostedService>();
builder.Services.AddHostedService<PrepaymentMaturityHostedService>();
builder.Services.AddHostedService<DailyRemittanceHostedService>();
builder.Services.AddHostedService<HolidayDecisionNotificationWorker>();

// Cookie Authentication
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "FleetLedger.Auth";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest; // Supports both HTTPS prod and local dev
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.LoginPath = "/login";
        options.LogoutPath = "/logout";
        options.AccessDeniedPath = "/login";
        options.Events = new CookieAuthenticationEvents
        {
            OnRedirectToLogin = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api") ||
                    ctx.Request.Headers.Accept.Any(a => a?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true))
                {
                    ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    ctx.Response.ContentType = "application/json";
                    return ctx.Response.WriteAsync("{\"message\":\"Session expired. Please log in again.\"}");
                }
                ctx.Response.Redirect(ctx.RedirectUri);
                return Task.CompletedTask;
            },
            OnRedirectToAccessDenied = ctx =>
            {
                if (ctx.Request.Path.StartsWithSegments("/api") ||
                    ctx.Request.Headers.Accept.Any(a => a?.Contains("application/json", StringComparison.OrdinalIgnoreCase) == true))
                {
                    ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                    ctx.Response.ContentType = "application/json";
                    return ctx.Response.WriteAsync("{\"message\":\"Access denied for your current role.\"}");
                }
                ctx.Response.Redirect(ctx.RedirectUri);
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();
builder.Services.AddControllersWithViews()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.Converters.Add(new LenientEnumJsonConverterFactory());
    });
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
});

// SignalR for real-time push notifications
builder.Services.AddSignalR();
builder.Services.AddScoped<IFleetPushService, SignalRFleetPushService>();

// SMTP Email Service
builder.Services.Configure<SmtpSettings>(builder.Configuration.GetSection("SmtpSettings"));
builder.Services.AddScoped<IEmailService, SmtpEmailService>();

// Rate Limiting: brute-force protection on login + general API throttle
builder.Services.AddRateLimiter(options =>
{
    // Fixed-window: max 5 login attempts per minute per IP
    options.AddFixedWindowLimiter("login", o =>
    {
        o.PermitLimit = 5;
        o.Window = TimeSpan.FromMinutes(1);
        o.QueueLimit = 0;
    });

    // Sliding-window: 300 API requests per minute per IP
    options.AddSlidingWindowLimiter("api", o =>
    {
        o.PermitLimit = 300;
        o.Window = TimeSpan.FromMinutes(1);
        o.SegmentsPerWindow = 6;
        o.QueueLimit = 0;
    });

    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
});

var app = builder.Build();

// Explicit Migration vs Development Seeding Guard
if (args.Contains("--migrate"))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<FleetLedgerDbContext>();
    await db.Database.MigrateAsync();
    Console.WriteLine("Database schema migration completed successfully.");
    return;
}

try
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<FleetLedgerDbContext>();
    var hasher = scope.ServiceProvider.GetRequiredService<IPasswordHasher>();
    await DatabaseInitializer.InitializeAsync(db, seedSampleData: app.Environment.IsDevelopment());

    var ownerAccount = await db.Owners.FirstOrDefaultAsync(o => o.Username == "owner");
    string ownerHash = hasher.HashPassword("Owner@123", out string ownerSalt);
    if (ownerAccount == null)
    {
        db.Owners.Add(new FleetLedger.Domain.Entities.Owner
        {
            Username = "owner",
            FullName = "Fleet Owner",
            Email = "owner@fleetledger.app",
            PhoneNumber = "+254700000000",
            PasswordHash = ownerHash,
            PasswordSalt = ownerSalt,
            Role = RolePermissions.Owner,
            CreatedAt = DateTime.UtcNow
        });
    }
    else
    {
        ownerAccount.PasswordHash = ownerHash;
        ownerAccount.PasswordSalt = ownerSalt;
        ownerAccount.Role = RolePermissions.Owner;
        ownerAccount.UpdatedAt = DateTime.UtcNow;
    }

    // Ensure User #1 also retains Owner role if it was empty
    var firstUser = await db.Owners.OrderBy(o => o.Id).FirstOrDefaultAsync();
    if (firstUser != null && string.IsNullOrWhiteSpace(firstUser.Role))
    {
        firstUser.Role = RolePermissions.Owner;
    }
    await db.SaveChangesAsync();

    var matrixSetting = await db.SystemSettings
        .AsNoTracking()
        .FirstOrDefaultAsync(s => s.SettingKey == RolePermissions.MatrixSettingKey);
    if (matrixSetting != null && !string.IsNullOrWhiteSpace(matrixSetting.SettingValue))
    {
        var parsedMatrix = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, bool>>>(matrixSetting.SettingValue);
        RolePermissions.ApplyCustomMatrix(parsedMatrix);
    }
}
catch (Exception ex)
{
    Console.WriteLine($"Database Initialization Notice: {ex.Message}");
}

// Production security middleware
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
    app.UseHttpsRedirection();
}

// Security Headers Middleware
app.Use(async (context, next) =>
{
    context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
    context.Response.Headers.Append("X-Frame-Options", "DENY");
    context.Response.Headers.Append("Referrer-Policy", "strict-origin-when-cross-origin");
    context.Response.Headers.Append("Permissions-Policy", "camera=(), microphone=(), geolocation=()");
    context.Response.Headers.Append("Content-Security-Policy",
        "default-src 'self'; " +
        "script-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net; " +
        "style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net https://fonts.googleapis.com; " +
        "img-src 'self' data:; " +
        "font-src 'self' https://cdn.jsdelivr.net https://fonts.gstatic.com; " +
        "connect-src 'self' ws: wss: https://cdn.jsdelivr.net https://fonts.googleapis.com https://fonts.gstatic.com; " +
        "manifest-src 'self';");
    await next();
});

// Configure Static Files with MIME mappings
var provider = new FileExtensionContentTypeProvider();
provider.Mappings[".webmanifest"] = "application/manifest+json";
provider.Mappings[".flb"] = "application/octet-stream";

app.UseStaticFiles(new StaticFileOptions
{
    ContentTypeProvider = provider
});

app.UseRouting();
app.UseAuthentication();
app.Use(async (context, next) =>
{
    if (context.User.Identity is ClaimsIdentity { IsAuthenticated: true } identity)
    {
        string resolvedRole = identity.FindFirst(ClaimTypes.Role)?.Value ?? RolePermissions.Owner;
        var username = identity.Name;
        if (!string.IsNullOrWhiteSpace(username))
        {
            try
            {
                var db = context.RequestServices.GetRequiredService<FleetLedgerDbContext>();
                var dbRole = await db.Owners
                    .AsNoTracking()
                    .Where(o => o.Username == username)
                    .Select(o => o.Role)
                    .FirstOrDefaultAsync();
                if (!string.IsNullOrWhiteSpace(dbRole))
                {
                    resolvedRole = dbRole;
                }
            }
            catch
            {
                // Fallback to claim or Owner
            }
        }

        foreach (var existing in identity.FindAll(ClaimTypes.Role).ToList())
        {
            identity.RemoveClaim(existing);
        }
        identity.AddClaim(new Claim(ClaimTypes.Role, resolvedRole));
    }
    await next();
});
app.UseAuthorization();
app.UseRateLimiter();

app.MapControllers();
app.MapDefaultControllerRoute();
app.MapHub<FleetHub>("/hubs/fleet");
app.MapFallbackToController("Index", "Home");

app.Run();
