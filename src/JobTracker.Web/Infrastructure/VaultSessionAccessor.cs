using JobTracker.Application.Vault;
using JobTracker.Data;
using JobTracker.Data.Security;

namespace JobTracker.Web.Infrastructure;

/// <summary>
/// Connects the request to its unlocked vault. The browser holds only a random session id in a cookie; the key itself
/// stays in <see cref="VaultSessionStore"/> in server memory. The cookie alone opens nothing: it is checked against the
/// signed-in user, and the user's own sign-in cookie is needed as well.
/// </summary>
public sealed class VaultSessionAccessor(IHttpContextAccessor accessor, VaultSessionStore store)
{
    public const string CookieName = "jt-vault";
    private const string ItemKey = "jt-vault-session";

    /// <summary>The session id for this request: one set earlier in the same request, otherwise the cookie.</summary>
    public string? SessionId =>
        accessor.HttpContext is { } context
            ? context.Items[ItemKey] as string ?? context.Request.Cookies[CookieName]
            : null;

    public byte[]? GetKey(string userId) => store.GetKey(SessionId, userId);

    public bool IsUnlocked(string userId)
    {
        var key = GetKey(userId);
        if (key is null)
        {
            return false;
        }

        System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        return true;
    }

    /// <summary>Points the browser at a session (after unlocking, or when a setup starts).</summary>
    public void Attach(string sessionId)
    {
        var context = accessor.HttpContext ?? throw new InvalidOperationException("No request.");
        context.Items[ItemKey] = sessionId;
        context.Response.Cookies.Append(CookieName, sessionId, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Lax,
            IsEssential = true,
            Path = "/",
        });
    }

    /// <summary>Locks this browser's vault: wipes the key from memory and forgets the cookie.</summary>
    public void Lock()
    {
        store.Remove(SessionId);
        if (accessor.HttpContext is { } context)
        {
            context.Items.Remove(ItemKey);
            context.Response.Cookies.Delete(CookieName, new CookieOptions { Secure = true, SameSite = SameSiteMode.Lax, Path = "/" });
        }
    }
}

/// <summary>Gives the DbContext the key of the signed-in user, and only of the signed-in user.</summary>
public sealed class HttpVaultKeyProvider(VaultSessionAccessor sessions, ICurrentUser currentUser) : IVaultKeyProvider
{
    public byte[]? GetKey(string userId) =>
        string.Equals(currentUser.UserId, userId, StringComparison.Ordinal) ? sessions.GetKey(userId) : null;
}
