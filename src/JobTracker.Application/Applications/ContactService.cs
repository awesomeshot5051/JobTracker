using JobTracker.Data;
using JobTracker.Data.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Application.Applications;

/// <summary>Contacts for one of the signed-in user's applications. A contact is only reachable through its own application.</summary>
public sealed class ContactService(ApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    public async Task<Contact?> AddAsync(Guid applicationId, ContactInput input, CancellationToken cancellationToken = default)
    {
        InputValidation.EnsureValid(input);
        var application = await FindApplicationAsync(applicationId, cancellationToken);
        if (application is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var contact = new Contact { UserId = UserId, JobApplicationId = application.Id, CreatedAt = now };
        Apply(contact, input);
        db.Contacts.Add(contact);
        application.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return contact;
    }

    public async Task<Contact?> GetAsync(Guid applicationId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        return await db.Contacts.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == contactId && c.JobApplicationId == applicationId && c.UserId == userId, cancellationToken);
    }

    public async Task<bool> UpdateAsync(Guid applicationId, Guid contactId, ContactInput input, CancellationToken cancellationToken = default)
    {
        InputValidation.EnsureValid(input);
        var userId = UserId;
        var contact = await db.Contacts
            .SingleOrDefaultAsync(c => c.Id == contactId && c.JobApplicationId == applicationId && c.UserId == userId, cancellationToken);
        if (contact is null)
        {
            return false;
        }

        Apply(contact, input);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<bool> DeleteAsync(Guid applicationId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        var contact = await db.Contacts
            .SingleOrDefaultAsync(c => c.Id == contactId && c.JobApplicationId == applicationId && c.UserId == userId, cancellationToken);
        if (contact is null)
        {
            return false;
        }

        db.Contacts.Remove(contact);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private Task<JobApplication?> FindApplicationAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var userId = UserId;
        return db.JobApplications.SingleOrDefaultAsync(a => a.Id == applicationId && a.UserId == userId, cancellationToken);
    }

    private static void Apply(Contact contact, ContactInput input)
    {
        contact.Name = input.Name.Trim();
        contact.Role = InputValidation.Clean(input.Role);
        contact.Email = InputValidation.Clean(input.Email);
        contact.Phone = InputValidation.Clean(input.Phone);
        contact.LinkedInUrl = InputValidation.Clean(input.LinkedInUrl);
    }
}
