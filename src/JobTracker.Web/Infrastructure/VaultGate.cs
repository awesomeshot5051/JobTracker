using System.Security.Claims;
using JobTracker.Application.Vault;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.RazorPages;

namespace JobTracker.Web.Infrastructure;

/// <summary>Marks a page that works without an unlocked vault (sign in, security settings, the vault pages themselves).</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class AllowLockedVaultAttribute : Attribute
{
}

/// <summary>
/// Fail-closed gate: every page that is not marked as vault-free needs an unlocked vault for a signed-in user. A user
/// without a vault is sent to set one up, a user whose vault is locked (new sign in, restart, idle timeout) is sent to
/// unlock it. A page someone forgets to mark is therefore protected, not exposed.
/// </summary>
public sealed class VaultGateFilter(VaultSessionAccessor sessions, VaultService vaults) : IAsyncPageFilter
{
    public Task OnPageHandlerSelectionAsync(PageHandlerSelectedContext context) => Task.CompletedTask;

    public async Task OnPageHandlerExecutionAsync(PageHandlerExecutingContext context, PageHandlerExecutionDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (http.User.Identity?.IsAuthenticated != true
            || userId is null
            || context.ActionDescriptor.EndpointMetadata.OfType<AllowLockedVaultAttribute>().Any()
            || sessions.IsUnlocked(userId))
        {
            await next();
            return;
        }

        var returnUrl = http.Request.Method == HttpMethods.Get ? http.Request.Path + http.Request.QueryString : null;
        var page = await vaults.LoadAsync(userId, http.RequestAborted) is null ? "/Vault/Setup" : "/Vault/Unlock";
        context.Result = new Microsoft.AspNetCore.Mvc.RedirectToPageResult(page, new { returnUrl });
    }
}

public static class VaultGateConventions
{
    /// <summary>Everything under /Account (sign in, security settings) and /Vault works while locked, except "download my data".</summary>
    public static void ApplyVaultGateConventions(this RazorPagesOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Conventions.AddFolderApplicationModelConvention("/Account", Allow);
        options.Conventions.AddFolderApplicationModelConvention("/Vault", Allow);
        options.Conventions.AddPageApplicationModelConvention("/Error", Allow);
        options.Conventions.AddPageApplicationModelConvention("/Privacy", Allow);
        options.Conventions.AddPageApplicationModelConvention("/Index", Allow);

        static void Allow(PageApplicationModel model)
        {
            // Exporting the data needs the key, so that page keeps the gate.
            if (!string.Equals(model.ViewEnginePath, "/Account/Manage/Data", StringComparison.Ordinal))
            {
                model.EndpointMetadata.Add(new AllowLockedVaultAttribute());
            }
        }
    }
}
