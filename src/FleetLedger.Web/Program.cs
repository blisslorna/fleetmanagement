using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Claims;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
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
using FleetLedger.Web;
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

// Rate Limiting: per-IP brute-force protection on login & password reset + general API throttle
builder.Services.AddRateLimiter(options =>
{
    static string GetClientIpKey(HttpContext ctx) =>
        ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    // Fixed-window: max 5 login attempts per minute per client IP
    options.AddPolicy("login", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: GetClientIpKey(ctx),
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // Fixed-window: max 5 password-reset / code-verification attempts per 5 minutes per client IP
    options.AddPolicy("password-reset", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: GetClientIpKey(ctx),
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(5),
                QueueLimit = 0
            }));

    // Sliding-window: 300 API requests per minute per client IP
    options.AddPolicy("api", ctx =>
        RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: GetClientIpKey(ctx),
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 300,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 6,
                QueueLimit = 0
            }));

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

    // Strictly gated to Development first-run only; never resets an existing Owner password in any environment.
    await StartupOwnerSeeder.EnsureDevelopmentOwnerAsync(db, hasher, app.Environment.IsDevelopment());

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
        string? username = identity.Name;
        string? resolvedRole = null;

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
                // Fail closed: do not escalate on DB failure
                resolvedRole = null;
            }
        }

        // Fail closed if the user was deleted, has no valid role, or session claims are incomplete
        if (string.IsNullOrWhiteSpace(resolvedRole))
        {
            await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            context.User = new ClaimsPrincipal(new ClaimsIdentity());
            if (context.Request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{\"message\":\"Session is no longer valid. Please log in again.\"}");
                return;
            }
        }
        else
        {
            foreach (var existing in identity.FindAll(ClaimTypes.Role).ToList())
            {
                identity.RemoveClaim(existing);
            }
            identity.AddClaim(new Claim(ClaimTypes.Role, resolvedRole));
        }
    }
    await next();
});
app.UseAuthorization();

// Issue readable XSRF-TOKEN cookie and enforce X-CSRF-TOKEN on cookie-authenticated state-changing API calls
app.Use(async (context, next) =>
{
    var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
    string method = context.Request.Method;
    var path = context.Request.Path;

    if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method))
    {
        var tokens = antiforgery.GetAndStoreTokens(context);
        if (!string.IsNullOrEmpty(tokens.RequestToken))
        {
            context.Response.Cookies.Append("XSRF-TOKEN", tokens.RequestToken, new CookieOptions
            {
                HttpOnly = false,
                SameSite = SameSiteMode.Lax,
                Secure = context.Request.IsHttps,
                Path = "/"
            });
        }
    }
    else if ((HttpMethods.IsPost(method) || HttpMethods.IsPut(method) || HttpMethods.IsDelete(method) || HttpMethods.IsPatch(method)) &&
             context.User.Identity?.IsAuthenticated == true &&
             path.StartsWithSegments("/api") &&
             !path.StartsWithSegments("/api/bank-recon/webhook") &&
             !path.StartsWithSegments("/api/auth"))
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("{\"success\":false,\"message\":\"Invalid or missing CSRF token. Please refresh the page and retry.\"}");
            return;
        }
    }

    await next();
});

app.UseRateLimiter();

app.MapControllers();
app.MapDefaultControllerRoute();
app.MapHub<FleetHub>("/hubs/fleet");
app.MapFallbackToController("Index", "Home");

app.Run();

namespace FleetLedger.Web
{
    public static class StartupOwnerSeeder
    {
        public static async Task EnsureDevelopmentOwnerAsync(
            FleetLedgerDbContext db,
            IPasswordHasher hasher,
            bool isDevelopment)
        {
            if (!isDevelopment)
            {
                return;
            }

            bool hasAnyOwners = await db.Owners.AnyAsync();
            if (hasAnyOwners)
            {
                return;
            }

            string ownerHash = hasher.HashPassword("Owner@123", out string ownerSalt);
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
            await db.SaveChangesAsync();
        }
    }
}
