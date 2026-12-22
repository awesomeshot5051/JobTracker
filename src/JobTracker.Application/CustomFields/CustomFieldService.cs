using System.ComponentModel.DataAnnotations;
using JobTracker.Application.Applications;
using JobTracker.Data;
using JobTracker.Data.Domain;
using Microsoft.EntityFrameworkCore;

namespace JobTracker.Application.CustomFields;

/// <summary>A user's own custom field definitions. They are shared-table rows scoped to the user, never separate tables.</summary>
public sealed class CustomFieldService(ApplicationDbContext db, ICurrentUser currentUser, TimeProvider clock)
{
    public const int MaxFieldsPerUser = 20;

    private string UserId => currentUser.UserId ?? throw new InvalidOperationException("No signed-in user.");

    public async Task<IReadOnlyList<CustomFieldDefinition>> ListAsync(CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        return await db.CustomFieldDefinitions.AsNoTracking()
            .Where(d => d.UserId == userId)
            .OrderBy(d => d.CreatedAt).ThenBy(d => d.Id)
            .ToListAsync(cancellationToken);
    }

    public async Task<CustomFieldDefinition?> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        return await db.CustomFieldDefinitions.AsNoTracking().SingleOrDefaultAsync(d => d.Id == id && d.UserId == userId, cancellationToken);
    }

    public async Task<CustomFieldDefinition> CreateAsync(CustomFieldInput input, CancellationToken cancellationToken = default)
    {
        InputValidation.EnsureValid(input);
        var userId = UserId;
        var name = input.Name.Trim();

        if (await db.CustomFieldDefinitions.CountAsync(d => d.UserId == userId, cancellationToken) >= MaxFieldsPerUser)
        {
            throw new ValidationException($"You can have at most {MaxFieldsPerUser} custom fields.");
        }

        await EnsureNameFreeAsync(userId, name, exceptId: null, cancellationToken);

        var definition = new CustomFieldDefinition
        {
            UserId = userId,
            Name = name,
            Type = input.Type,
            OptionsJson = input.Type == CustomFieldType.Select ? CustomFieldValues.SerializeOptions(input.OptionList()) : null,
            CreatedAt = clock.GetUtcNow(),
        };
        db.CustomFieldDefinitions.Add(definition);
        await db.SaveChangesAsync(cancellationToken);
        return definition;
    }

    /// <summary>Renames a field and, for Select fields, replaces the choices. The type cannot change once data may exist.</summary>
    public async Task<bool> UpdateAsync(Guid id, CustomFieldInput input, CancellationToken cancellationToken = default)
    {
        InputValidation.EnsureValid(input);
        var userId = UserId;
        var definition = await db.CustomFieldDefinitions.SingleOrDefaultAsync(d => d.Id == id && d.UserId == userId, cancellationToken);
        if (definition is null)
        {
            return false;
        }

        var name = input.Name.Trim();
        await EnsureNameFreeAsync(userId, name, id, cancellationToken);
        definition.Name = name;
        if (definition.Type == CustomFieldType.Select)
        {
            var options = input.OptionList().ToList();
            if (options.Count < 2)
            {
                throw new ValidationException("Add at least two choices, one per line.");
            }

            definition.OptionsJson = CustomFieldValues.SerializeOptions(options);
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Deletes a field and removes its values from every one of the user's applications.</summary>
    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var userId = UserId;
        var definition = await db.CustomFieldDefinitions.SingleOrDefaultAsync(d => d.Id == id && d.UserId == userId, cancellationToken);
        if (definition is null)
        {
            return false;
        }

        // The values are encrypted, so the database cannot look for the field id inside them: check each row here.
        var carrying = await db.JobApplications
            .Where(a => a.UserId == userId && a.CustomFieldsJson != null)
            .ToListAsync(cancellationToken);
        foreach (var application in carrying)
        {
            var values = CustomFieldValues.Parse(application.CustomFieldsJson);
            if (values.Remove(id))
            {
                application.CustomFieldsJson = CustomFieldValues.Serialize(values);
            }
        }

        db.CustomFieldDefinitions.Remove(definition);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task EnsureNameFreeAsync(string userId, string name, Guid? exceptId, CancellationToken cancellationToken)
    {
        // Names are encrypted, so the database cannot enforce this (and a user has at most 20 fields): compare here,
        // ignoring case like the old collation did, so "Salary" and "salary" still clash.
        var names = await db.CustomFieldDefinitions.AsNoTracking()
            .Where(d => d.UserId == userId && d.Id != exceptId)
            .ToListAsync(cancellationToken);
        if (names.Any(d => TextOrder.Equal(d.Name, name)))
        {
            throw new ValidationException("You already have a custom field with that name.");
        }
    }
}
