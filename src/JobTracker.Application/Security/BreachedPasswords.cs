using System.Security.Cryptography;
using System.Text;
using JobTracker.Application.Options;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace JobTracker.Application.Security;

public interface IBreachedPasswordChecker
{
    /// <summary>True when the password appears in a known breach. False when it does not, or when the check could not run.</summary>
    Task<bool> IsBreachedAsync(string password, CancellationToken cancellationToken = default);
}

/// <summary>
/// Asks the Pwned Passwords range API. Only the first 5 hex characters of the password's SHA-1 are sent; the API returns
/// every known suffix with that prefix and the match is made here, so the password and its full hash never leave the server.
/// "Add-Padding" hides how many suffixes really matched.
/// </summary>
public sealed partial class PwnedPasswordsChecker(HttpClient http, IOptions<PasswordSecurityOptions> options, ILogger<PwnedPasswordsChecker> logger)
    : IBreachedPasswordChecker
{
    public async Task<bool> IsBreachedAsync(string password, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(password);
        if (!options.Value.BreachCheckEnabled)
        {
            return false;
        }

        // The range API is defined in terms of SHA-1. It is a lookup key here, not a security boundary.
#pragma warning disable CA5350
        var digest = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
#pragma warning restore CA5350
        var prefix = digest[..5];
        var suffix = digest[5..];
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "range/" + prefix);
            request.Headers.Add("Add-Padding", "true");
            using var response = await http.SendAsync(request, cancellationToken);
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            foreach (var line in body.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var parts = line.Split(':');
                if (parts.Length == 2
                    && string.Equals(parts[0], suffix, StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var count)
                    && count > 0)
                {
                    return true;
                }
            }

            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            // Fail open: an outage at the breach service must not stop people from signing up or resetting a password.
            LogCheckUnavailable(logger, ex.GetType().Name);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The breached-password check could not run ({Reason}); the password was accepted without it")]
    private static partial void LogCheckUnavailable(ILogger logger, string reason);
}

/// <summary>Rejects passwords that appear in known breaches, wherever Identity validates a new password.</summary>
public sealed class BreachedPasswordValidator(IBreachedPasswordChecker checker) : IPasswordValidator<ApplicationUser>
{
    public const string Message = "That password has appeared in a known data breach, so it is not safe to use. Choose a different one.";

    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        if (string.IsNullOrEmpty(password) || !await checker.IsBreachedAsync(password))
        {
            return IdentityResult.Success;
        }

        return IdentityResult.Failed(new IdentityError { Code = "PasswordBreached", Description = Message });
    }
}
