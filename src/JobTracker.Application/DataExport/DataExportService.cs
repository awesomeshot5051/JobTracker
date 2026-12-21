using System.IO.Compression;
using System.Text;
using System.Text.Json;
using JobTracker.Application.Applications;
using JobTracker.Application.Csv;
using JobTracker.Application.CustomFields;
using JobTracker.Data;
using JobTracker.Data.Identity;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Application.DataExport;

/// <summary>
/// "Download my data": a ZIP with everything the signed-in user has stored, in open formats. It never includes
/// secrets: no password hash, security stamp, authenticator key, recovery codes, or passkey keys.
/// </summary>
public sealed class DataExportService(
    ApplicationDbContext db,
    ICurrentUser currentUser,
    UserManager<ApplicationUser> userManager,
    TimeProvider clock)
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    public async Task<byte[]> BuildZipAsync(CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        var user = await userManager.FindByIdAsync(userId) ?? throw new InvalidOperationException("The user no longer exists.");

        var definitions = await db.CustomFieldDefinitions.AsNoTracking().Where(d => d.UserId == userId).OrderBy(d => d.CreatedAt).ToListAsync(cancellationToken);
        var applications = await db.JobApplications.AsNoTracking().Where(a => a.UserId == userId).OrderBy(a => a.CreatedAt).ThenBy(a => a.Id).ToListAsync(cancellationToken);
        var names = applications.ToDictionary(a => a.Id, a => $"{a.Company} / {a.JobTitle}");

        var contacts = await db.Contacts.AsNoTracking().Where(c => c.UserId == userId).OrderBy(c => c.CreatedAt).ToListAsync(cancellationToken);
        var interactions = await db.Interactions.AsNoTracking().Where(i => i.UserId == userId).OrderBy(i => i.OccurredAt).ToListAsync(cancellationToken);
        var passkeys = await userManager.GetPasskeysAsync(user);
        var logins = await userManager.GetLoginsAsync(user);

        var account = new
        {
            exportedAt = clock.GetUtcNow(),
            account = new
            {
                email = user.Email,
                emailConfirmed = user.EmailConfirmed,
                createdAt = user.CreatedAt,
                hasPassword = await userManager.HasPasswordAsync(user),
                authenticatorAppEnabled = user.TwoFactorEnabled,
                passkeys = passkeys.Select(p => new { name = p.Name, createdAt = p.CreatedAt }),
                linkedAccounts = logins.Select(l => l.ProviderDisplayName ?? l.LoginProvider),
            },
            customFields = definitions.Select(d => new { d.Name, type = d.Type.ToString(), options = CustomFieldValues.ParseOptions(d.OptionsJson) }),
            counts = new { applications = applications.Count, contacts = contacts.Count, interactions = interactions.Count },
        };

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "account.json", JsonSerializer.Serialize(account, Pretty));
            Add(zip, "applications.csv", ApplicationCsv.Export(applications, definitions));
            Add(zip, "contacts.csv", CsvFormat.Write(
                [["Application", "Name", "Role", "Email", "Phone", "LinkedIn URL"],
                 .. contacts.Select(c => (IReadOnlyList<string?>)[names.GetValueOrDefault(c.JobApplicationId), c.Name, c.Role, c.Email, c.Phone, c.LinkedInUrl])]));
            Add(zip, "interactions.csv", CsvFormat.Write(
                [["Application", "When (UTC)", "Type", "What happened"],
                 .. interactions.Select(i => (IReadOnlyList<string?>)[names.GetValueOrDefault(i.JobApplicationId), i.OccurredAt.UtcDateTime.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture), i.Type.ToString(), i.Summary])]));
        }

        return stream.ToArray();
    }

    private static void Add(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        writer.Write(content);
    }
}
