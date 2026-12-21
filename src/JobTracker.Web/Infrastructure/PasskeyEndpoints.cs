using JobTracker.Application.Security;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;

namespace JobTracker.Web.Infrastructure;

/// <summary>
/// The two JSON endpoints the browser calls to start a passkey ceremony. Both need a valid antiforgery header
/// and are covered by the same per-IP rate limit as the other auth endpoints.
/// </summary>
public static class PasskeyEndpoints
{
    public static IEndpointRouteBuilder MapPasskeyEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        var group = endpoints.MapGroup("/Account").RequireRateLimiting(WebHardeningExtensions.AuthPolicy);

        // Needs a signed-in user, but a password-only session is fine: that is how the first factor is enrolled.
        group.MapPost("/PasskeyCreationOptions", async (
            HttpContext context,
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            SecondFactorService secondFactor,
            IAntiforgery antiforgery) =>
        {
            if (!await IsValidAntiforgeryAsync(antiforgery, context))
            {
                return Results.BadRequest();
            }

            var user = await userManager.GetUserAsync(context.User);
            if (user is null)
            {
                return Results.Unauthorized();
            }

            if (!await secondFactor.MayEnrollAsync(context.User, user))
            {
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            }

            var userName = await userManager.GetUserNameAsync(user) ?? "User";
            var json = await signInManager.MakePasskeyCreationOptionsAsync(new PasskeyUserEntity
            {
                Id = await userManager.GetUserIdAsync(user),
                Name = userName,
                DisplayName = userName,
            });
            return Results.Content(json, "application/json");
        }).RequireAuthorization();

        // Anonymous callers get options for a discoverable-credential sign in. A signed-in caller (proving the
        // second factor after a password) gets options restricted to their own passkeys.
        group.MapPost("/PasskeyRequestOptions", async (
            HttpContext context,
            UserManager<ApplicationUser> userManager,
            SignInManager<ApplicationUser> signInManager,
            IAntiforgery antiforgery) =>
        {
            if (!await IsValidAntiforgeryAsync(antiforgery, context))
            {
                return Results.BadRequest();
            }

            var user = context.User.Identity?.IsAuthenticated == true ? await userManager.GetUserAsync(context.User) : null;
            var json = await signInManager.MakePasskeyRequestOptionsAsync(user);
            return Results.Content(json, "application/json");
        }).AllowAnonymous();

        return endpoints;
    }

    private static async Task<bool> IsValidAntiforgeryAsync(IAntiforgery antiforgery, HttpContext context)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(context);
            return true;
        }
        catch (AntiforgeryValidationException)
        {
            return false;
        }
    }
}
