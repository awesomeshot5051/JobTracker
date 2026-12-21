using System.Security.Claims;
using JobTracker.Data;

namespace JobTracker.Web.Infrastructure;

/// <summary>The signed-in user for this request, taken from the auth cookie. Null when nobody is signed in.</summary>
public sealed class HttpContextCurrentUser(IHttpContextAccessor accessor) : ICurrentUser
{
    public string? UserId => accessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
}
