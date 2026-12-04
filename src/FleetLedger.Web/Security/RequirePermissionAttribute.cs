using System;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using FleetLedger.Application.Common;
using FleetLedger.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.DependencyInjection;

namespace FleetLedger.Web.Security;

/// <summary>
/// Enforces granular View/Edit permission keys from RolePermissions on Web API controllers and endpoints.
/// Succeeds if the caller holds ANY of the specified permission keys.
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequirePermissionAttribute(params string[] permissionKeys) : Attribute, IAsyncAuthorizationFilter
{
    public string[] PermissionKeys { get; } = permissionKeys ?? [];

    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        if (context.ActionDescriptor.EndpointMetadata.OfType<IAllowAnonymous>().Any())
            return;

        var user = context.HttpContext.User;
        if (user?.Identity?.IsAuthenticated != true)
            return; // Handled by [Authorize] challenge (401/302)

        if (PermissionKeys.Length == 0)
            return;

        string? role = user.FindFirstValue(ClaimTypes.Role);
        bool granted = PermissionKeys.Any(k => RolePermissions.HasPermission(role, k));
        if (granted)
            return;

        try
        {
            var audit = context.HttpContext.RequestServices.GetService<IAuditService>();
            if (audit != null)
            {
                string actor = user.Identity?.Name ?? "Unknown";
                string reqKeys = string.Join(" | ", PermissionKeys);
                await audit.LogAsync(
                    "AuthorizationDenied",
                    "AccessControl",
                    context.HttpContext.Request.Path.Value,
                    null,
                    reqKeys,
                    $"User '{actor}' with role '{role}' was denied access to '{context.HttpContext.Request.Method} {context.HttpContext.Request.Path}' (required: {reqKeys}).",
                    actor);
            }
        }
        catch
        {
            // Audit logging must not obscure 403 response
        }

        context.Result = new ObjectResult(new
        {
            success = false,
            message = "You do not have permission to perform this action."
        })
        {
            StatusCode = 403
        };
    }
}
