using System.Globalization;
using QRCoder;

namespace JobTracker.Application.Security;

/// <summary>Builds the otpauth:// URI and QR code for authenticator app enrollment.</summary>
public static class AuthenticatorSetup
{
    public const string Issuer = "JobTracker";

    public static string BuildUri(string email, string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(email);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var issuer = Uri.EscapeDataString(Issuer);
        return string.Create(CultureInfo.InvariantCulture,
            $"otpauth://totp/{issuer}:{Uri.EscapeDataString(email)}?secret={key}&issuer={issuer}&digits=6");
    }

    /// <summary>Returns inline SVG markup (no scripts, no inline styles, so it works under a strict CSP).</summary>
    public static string ToSvg(string payload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(payload);
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(payload, QRCodeGenerator.ECCLevel.Q);
        var svg = new SvgQRCode(data);
        return svg.GetGraphic(10, "#000000", "#ffffff", drawQuietZones: true, SvgQRCode.SizingMode.ViewBoxAttribute);
    }

    /// <summary>Formats the base32 key in lowercase groups of four so it is easy to type.</summary>
    public static string FormatKey(string key)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var groups = new List<string>();
        for (var i = 0; i < key.Length; i += 4)
        {
            groups.Add(key.Substring(i, Math.Min(4, key.Length - i)));
        }

        return string.Join(' ', groups).ToLowerInvariant();
    }
}
