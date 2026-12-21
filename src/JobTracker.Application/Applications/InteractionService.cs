using JobTracker.Data;
using JobTracker.Data.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Application.Applications;

/// <summary>The timeline of one of the signed-in user's applications.</summary>
public sealed class InteractionService(ApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    public async Task<Interaction?> AddAsync(Guid applicationId, InteractionInput input, CancellationToken cancellationToken = default)
    {
        InputValidation.EnsureValid(input);
        if (!Enum.IsDefined(input.Type))
        {
            throw new System.ComponentModel.DataAnnotations.ValidationException("The interaction type is not valid.");
        }

        var userId = UserId;
        var application = await db.JobApplications.SingleOrDefaultAsync(a => a.Id == applicationId && a.UserId == userId, cancellationToken);
        if (application is null)
        {
            return null;
        }

        var now = clock.GetUtcNow();
        var interaction = new Interaction
        {
            UserId = userId,
            JobApplicationId = application.Id,
            OccurredAt = input.OccurredAt.ToUniversalTime(),
            Type = input.Type,
            Summary = input.Summary.Trim(),
            CreatedAt = now,
        };
        db.Interactions.Add(interaction);
        application.UpdatedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        return interaction;
    }

    public async Task<bool> DeleteAsync(Guid applicationId, Guid interactionId, CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        var interaction = await db.Interactions
            .SingleOrDefaultAsync(i => i.Id == interactionId && i.JobApplicationId == applicationId && i.UserId == userId, cancellationToken);
        if (interaction is null)
        {
            return false;
        }

        db.Interactions.Remove(interaction);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}
