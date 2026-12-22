using JobTracker.Application.Applications;
using JobTracker.Application.CustomFields;
using JobTracker.Data;
using JobTracker.Data.Domain;
using JobTracker.Data.Security;
using JobTracker.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

/// <summary>
/// The privacy promise, tested at the lowest level that matters: what is actually in the MariaDB tables. These tests
/// read the database directly (as an operator, a backup thief, or anyone with the disk would) and fail if any
/// of a user's content is readable there.
/// </summary>
[Collection(MariaDbCollection.Name)]
public sealed class EncryptionTests(MariaDbFixture db) : IAsyncLifetime
{
    private TenantHarness _h = null!;
    private string _user = "";

    public async Task InitializeAsync()
    {
        _h = new TenantHarness(db.ConnectionString);
        _user = await _h.CreateUserAsync();
    }

    public async Task DisposeAsync() => await _h.DisposeAsync();

    private Task<T> Run<T>(Func<IServiceProvider, Task<T>> action, string? user = null) => _h.AsAsync(user ?? _user, action);

    /// <summary>Distinctive text for every field, so a leak anywhere is found by a plain substring search.</summary>
    private static readonly string[] Sentinels =
    [
        "Zyxcorp Holdings Qv7", "Chief Zyxwidget Officer", "https://zyx.example/careers/qv7", "ZyxBoard Qv7", "Zyxville Qv7",
        "Zyx private salary talk Qv7", "Zyx custom value Qv7", "Zyx Field Name Qv7", "Zyx Choice Alpha Qv7", "Zyx Choice Beta Qv7",
        "Zyx Contact Person Qv7", "Zyx Recruiter Role Qv7", "zyx.person.qv7@contact.example", "555-0199-Qv7", "https://linkedin.example/in/zyx-qv7",
        "Zyx interview summary Qv7", "7351984.25", "8462093",
    ];

    private async Task<Guid> CreateFullApplicationAsync(string? user = null)
    {
        var field = await Run(sp => sp.GetRequiredService<CustomFieldService>().CreateAsync(new CustomFieldInput
        {
            Name = "Zyx Field Name Qv7",
            Type = CustomFieldType.Select,
            Options = "Zyx Choice Alpha Qv7\nZyx Choice Beta Qv7",
        }), user);
        var input = new JobApplicationInput
        {
            Company = "Zyxcorp Holdings Qv7",
            JobTitle = "Chief Zyxwidget Officer",
            PostingUrl = "https://zyx.example/careers/qv7",
            Source = "ZyxBoard Qv7",
            Location = "Zyxville Qv7",
            PayMin = 7351984.25m,
            PayMax = 8462093m,
            PayPeriod = PayPeriod.Yearly,
            PayCurrency = "USD",
            Status = ApplicationStatus.Interviewing,
            Notes = "Zyx private salary talk Qv7",
        };
        input.CustomFields[field.Id] = "Zyx Choice Alpha Qv7";
        var app = await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input), user);
        await Run(sp => sp.GetRequiredService<ContactService>().AddAsync(app.Id, new ContactInput
        {
            Name = "Zyx Contact Person Qv7",
            Role = "Zyx Recruiter Role Qv7",
            Email = "zyx.person.qv7@contact.example",
            Phone = "555-0199-Qv7",
            LinkedInUrl = "https://linkedin.example/in/zyx-qv7",
        }), user);
        await Run(sp => sp.GetRequiredService<InteractionService>().AddAsync(app.Id, new InteractionInput
        {
            Type = InteractionType.Interview,
            Summary = "Zyx interview summary Qv7",
        }), user);
        return app.Id;
    }

    [Fact]
    public async Task Nothing_a_user_typed_is_readable_anywhere_in_the_database()
    {
        await CreateFullApplicationAsync();

        var dump = await RawDb.DumpEverythingAsync(db.ConnectionString);

        foreach (var sentinel in Sentinels)
        {
            Assert.DoesNotContain(sentinel, dump, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task The_application_still_reads_back_exactly_what_was_saved()
    {
        var id = await CreateFullApplicationAsync();

        var app = (await Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(id)))!;

        Assert.Equal("Zyxcorp Holdings Qv7", app.Company);
        Assert.Equal("Chief Zyxwidget Officer", app.JobTitle);
        Assert.Equal("https://zyx.example/careers/qv7", app.PostingUrl);
        Assert.Equal("ZyxBoard Qv7", app.Source);
        Assert.Equal("Zyxville Qv7", app.Location);
        Assert.Equal("Zyx private salary talk Qv7", app.Notes);
        Assert.Equal(7351984.25m, app.PayMin);
        Assert.Equal(8462093m, app.PayMax);
        Assert.Contains("Zyx Choice Alpha Qv7", app.CustomFieldsJson, StringComparison.Ordinal);
        var contact = Assert.Single(app.Contacts);
        Assert.Equal("Zyx Contact Person Qv7", contact.Name);
        Assert.Equal("zyx.person.qv7@contact.example", contact.Email);
        Assert.Equal("Zyx interview summary Qv7", Assert.Single(app.Interactions).Summary);
        var definition = Assert.Single(await Run(sp => sp.GetRequiredService<CustomFieldService>().ListAsync()));
        Assert.Equal("Zyx Field Name Qv7", definition.Name);
        Assert.Contains("Zyx Choice Beta Qv7", definition.OptionsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Every_encrypted_column_holds_the_versioned_envelope()
    {
        var id = await CreateFullApplicationAsync();
        var key = id.ToString();

        var app = (await RawDb.QueryAsync(db.ConnectionString,
            "SELECT Company, JobTitle, PostingUrl, Source, Location, Notes, CustomFieldsJson, Pay, PayMin, PayMax FROM JobApplications WHERE Id = @id", ("@id", key))).Single();
        foreach (var column in app.Take(8))
        {
            Assert.StartsWith(FieldCipher.Prefix, (string)column!, StringComparison.Ordinal);
        }

        // The old plain pay columns are empty for an account with a vault.
        Assert.Null(app[8]);
        Assert.Null(app[9]);

        var contact = (await RawDb.QueryAsync(db.ConnectionString, "SELECT Name, Role, Email, Phone, LinkedInUrl FROM Contacts WHERE JobApplicationId = @id", ("@id", key))).Single();
        Assert.All(contact, c => Assert.StartsWith(FieldCipher.Prefix, (string)c!, StringComparison.Ordinal));
        var summary = await RawDb.ScalarStringAsync(db.ConnectionString, "SELECT Summary FROM Interactions WHERE JobApplicationId = @id", ("@id", key));
        Assert.StartsWith(FieldCipher.Prefix, summary, StringComparison.Ordinal);
        var definition = (await RawDb.QueryAsync(db.ConnectionString, "SELECT Name, OptionsJson FROM CustomFieldDefinitions WHERE UserId = @u", ("@u", _user))).Single();
        Assert.All(definition, c => Assert.StartsWith(FieldCipher.Prefix, (string)c!, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Every_text_property_of_a_user_owned_table_is_encrypted_unless_it_is_on_the_reviewed_plain_list()
    {
        // A new text column added without IsEncrypted() fails here, so it cannot silently be stored in the clear.
        // UserId is the owner's id, PayCurrency is a three-letter code (the privacy page lists it as visible).
        string[] reviewedPlain = ["UserId", "PayCurrency"];
        await Run(sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            foreach (var type in context.Model.GetEntityTypes().Where(t => typeof(IEncryptedEntity).IsAssignableFrom(t.ClrType)))
            {
                var encrypted = context.EncryptedPropertyNames(type.ClrType).ToHashSet();
                foreach (var property in type.GetProperties().Where(p => p.ClrType == typeof(string) && p.GetValueConverter() is null))
                {
                    Assert.True(
                        encrypted.Contains(property.Name) || reviewedPlain.Contains(property.Name),
                        $"{type.ClrType.Name}.{property.Name} is a text column that is neither encrypted nor on the reviewed plain-text list.");
                }
            }

            return Task.FromResult(0);
        });
    }

    [Fact]
    public async Task The_declared_encrypted_columns_are_exactly_the_ones_the_privacy_page_promises()
    {
        await Run(sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            Assert.Equal(["Company", "CustomFieldsJson", "JobTitle", "Location", "Notes", "PayData", "PostingUrl", "Source"], context.EncryptedPropertyNames(typeof(JobApplication)).Order(StringComparer.Ordinal));
            Assert.Equal(["Email", "LinkedInUrl", "Name", "Phone", "Role"], context.EncryptedPropertyNames(typeof(Contact)).Order(StringComparer.Ordinal));
            Assert.Equal(["Summary"], context.EncryptedPropertyNames(typeof(Interaction)));
            Assert.Equal(["Name", "OptionsJson"], context.EncryptedPropertyNames(typeof(CustomFieldDefinition)).Order(StringComparer.Ordinal));
            return Task.FromResult(0);
        });
    }

    [Fact]
    public async Task The_same_text_saved_twice_is_stored_differently_each_time()
    {
        var first = await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Repeat Co Qv7", "Same")));
        var second = await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Repeat Co Qv7", "Same")));

        var stored = (await RawDb.QueryAsync(db.ConnectionString, "SELECT Company FROM JobApplications WHERE Id IN (@a, @b)", ("@a", first.Id.ToString()), ("@b", second.Id.ToString())))
            .Select(r => (string)r[0]!).ToList();

        Assert.Equal(2, stored.Count);
        Assert.NotEqual(stored[0], stored[1]);
    }

    [Fact]
    public async Task A_ciphertext_cannot_be_moved_to_another_row_column_or_user()
    {
        var mine = await CreateFullApplicationAsync();
        var other = await _h.CreateUserAsync();
        var theirs = (await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Other Co", "Other")), other)).Id;
        // Give the other user the same key, so only the binding (not the key) can stop a swap.
        _h.VaultKeys.Keys[other] = _h.VaultKeys.Keys[_user];

        async Task<string> Stored(Guid id, string column) =>
            (await RawDb.ScalarStringAsync(db.ConnectionString, $"SELECT `{column}` FROM JobApplications WHERE Id = @id", ("@id", id.ToString())))!;

        // 1. My company ciphertext copied into the other user's row.
        await RawDb.ExecuteAsync(db.ConnectionString, "UPDATE JobApplications SET Company = @c WHERE Id = @id", ("@c", await Stored(mine, "Company")), ("@id", theirs.ToString()));
        await Assert.ThrowsAsync<VaultDataException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(theirs), other));

        // 2. Two columns of my own row swapped.
        var company = await Stored(mine, "Company");
        var title = await Stored(mine, "JobTitle");
        await RawDb.ExecuteAsync(db.ConnectionString, "UPDATE JobApplications SET Company = @t, JobTitle = @c WHERE Id = @id", ("@t", title), ("@c", company), ("@id", mine.ToString()));
        await Assert.ThrowsAsync<VaultDataException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(mine)));
    }

    [Fact]
    public async Task A_changed_ciphertext_or_the_wrong_key_is_an_error_never_garbage()
    {
        var id = await CreateFullApplicationAsync();

        // Wrong key.
        var realKey = _h.VaultKeys.Keys[_user];
        _h.VaultKeys.Keys[_user] = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        await Assert.ThrowsAsync<VaultDataException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(id)));
        _h.VaultKeys.Keys[_user] = realKey;

        // One flipped character in the stored value.
        var notes = (await RawDb.ScalarStringAsync(db.ConnectionString, "SELECT Notes FROM JobApplications WHERE Id = @id", ("@id", id.ToString())))!;
        var flipped = notes[..^1] + (notes[^1] == 'A' ? 'B' : 'A');
        await RawDb.ExecuteAsync(db.ConnectionString, "UPDATE JobApplications SET Notes = @n WHERE Id = @id", ("@n", flipped), ("@id", id.ToString()));
        await Assert.ThrowsAsync<VaultDataException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(id)));
    }

    [Fact]
    public async Task A_plain_value_found_in_an_encrypted_column_is_refused()
    {
        var id = await CreateFullApplicationAsync();
        await RawDb.ExecuteAsync(db.ConnectionString, "UPDATE JobApplications SET Notes = 'plain text slipped in' WHERE Id = @id", ("@id", id.ToString()));

        await Assert.ThrowsAsync<VaultDataException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(id)));
    }

    [Fact]
    public async Task A_locked_vault_can_neither_read_nor_write_encrypted_data_and_writes_nothing()
    {
        var id = await CreateFullApplicationAsync();
        var key = _h.VaultKeys.Keys[_user];
        _h.VaultKeys.Keys.Remove(_user);

        await Assert.ThrowsAsync<VaultLockedException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(id)));
        await Assert.ThrowsAsync<VaultLockedException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().ListAsync(new JobApplicationQuery())));
        var before = (await _h.CountAllAsync(_user)).Applications;
        await Assert.ThrowsAsync<VaultLockedException>(() => Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(TenantHarness.SampleApplication("Locked Co", "X"))));
        Assert.Equal(before, (await _h.CountAllAsync(_user)).Applications);

        // Plain columns still work without the key (this is what the reminder email relies on), and the key brings everything back.
        Assert.Equal(1, await Run(sp => sp.GetRequiredService<ApplicationDbContext>().JobApplications.CountAsync(a => a.Status == ApplicationStatus.Interviewing)));
        _h.VaultKeys.Keys[_user] = key;
        Assert.NotNull(await Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(id)));
    }

    [Fact]
    public async Task Saving_without_changes_does_not_rewrite_ciphertext_and_an_edit_rewrites_only_what_changed()
    {
        var id = await CreateFullApplicationAsync();

        async Task<(string Company, string Notes)> Stored()
        {
            var row = (await RawDb.QueryAsync(db.ConnectionString, "SELECT Company, Notes FROM JobApplications WHERE Id = @id", ("@id", id.ToString()))).Single();
            return ((string)row[0]!, (string)row[1]!);
        }

        var before = await Stored();

        // Load it tracked, change nothing, save: no column is written.
        await Run(async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            var tracked = await context.JobApplications.SingleAsync(a => a.Id == id);
            Assert.Equal("Zyxcorp Holdings Qv7", tracked.Company);
            await context.SaveChangesAsync();
            return 0;
        });
        Assert.Equal(before, await Stored());

        // Change only the notes: the company ciphertext is untouched, the notes get a new one, and the entity stays plain and clean.
        await Run(async sp =>
        {
            var context = sp.GetRequiredService<ApplicationDbContext>();
            var tracked = await context.JobApplications.SingleAsync(a => a.Id == id);
            tracked.Notes = "Zyx edited notes Qv7";
            await context.SaveChangesAsync();
            Assert.Equal("Zyx edited notes Qv7", tracked.Notes);
            Assert.Equal("Zyxcorp Holdings Qv7", tracked.Company);
            Assert.Equal(EntityState.Unchanged, context.Entry(tracked).State);
            Assert.False(context.Entry(tracked).Property(a => a.Notes).IsModified);
            return 0;
        });
        var after = await Stored();
        Assert.Equal(before.Company, after.Company);
        Assert.NotEqual(before.Notes, after.Notes);
        Assert.DoesNotContain("Zyx edited", await RawDb.DumpEverythingAsync(db.ConnectionString), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Pay_round_trips_including_only_one_side_zero_and_nothing()
    {
        var service = (IServiceProvider sp) => sp.GetRequiredService<JobApplicationService>();
        var both = await Run(sp => service(sp).CreateAsync(Sample(100000.5m, 150000m)));
        var onlyMin = await Run(sp => service(sp).CreateAsync(Sample(0m, null)));
        var onlyMax = await Run(sp => service(sp).CreateAsync(Sample(null, 42m)));
        var none = await Run(sp => service(sp).CreateAsync(Sample(null, null)));

        var loaded = new Dictionary<string, JobApplication>
        {
            ["both"] = (await Run(sp => service(sp).GetAsync(both.Id)))!,
            ["min"] = (await Run(sp => service(sp).GetAsync(onlyMin.Id)))!,
            ["max"] = (await Run(sp => service(sp).GetAsync(onlyMax.Id)))!,
            ["none"] = (await Run(sp => service(sp).GetAsync(none.Id)))!,
        };

        Assert.Equal((100000.5m, 150000m), (loaded["both"].PayMin, loaded["both"].PayMax));
        Assert.Equal((0m, (decimal?)null), (loaded["min"].PayMin, loaded["min"].PayMax));
        Assert.Equal(((decimal?)null, 42m), (loaded["max"].PayMin, loaded["max"].PayMax));
        Assert.Equal(((decimal?)null, (decimal?)null), (loaded["none"].PayMin, loaded["none"].PayMax));
        Assert.Null(await RawDb.ScalarStringAsync(db.ConnectionString, "SELECT Pay FROM JobApplications WHERE Id = @id", ("@id", none.Id.ToString())));

        static JobApplicationInput Sample(decimal? min, decimal? max)
        {
            var input = TenantHarness.SampleApplication();
            input.PayMin = min;
            input.PayMax = max;
            input.PayPeriod = PayPeriod.Yearly;
            return input;
        }
    }

    [Fact]
    public async Task Search_and_sort_by_encrypted_fields_work_ignoring_case_and_accents_and_page_correctly()
    {
        var service = (IServiceProvider sp) => sp.GetRequiredService<JobApplicationService>();
        foreach (var (company, title, where) in new[] { ("Zeta Café", "Developer", "Remote"), ("alpha Works", "Designer", "Austin"), ("Mango Inc", "developer lead", "Remote"), ("Beta Ltd", "Writer", "Cairo") })
        {
            var input = TenantHarness.SampleApplication(company, title);
            input.Location = where;
            await Run(sp => service(sp).CreateAsync(input));
        }

        var cafe = await Run(sp => service(sp).ListAsync(new JobApplicationQuery { Search = "CAFE" }));
        Assert.Equal(["Zeta Café"], cafe.Items.Select(a => a.Company));

        var both = await Run(sp => service(sp).ListAsync(new JobApplicationQuery { Search = "developer remote" }));
        Assert.Equal(["Mango Inc", "Zeta Café"], both.Items.Select(a => a.Company).Order(StringComparer.Ordinal));

        var byCompany = await Run(sp => service(sp).ListAsync(new JobApplicationQuery { Sort = ApplicationSort.Company, Descending = false }));
        Assert.Equal(["alpha Works", "Beta Ltd", "Mango Inc", "Zeta Café"], byCompany.Items.Select(a => a.Company));
        Assert.Equal(4, byCompany.Total);

        var page = await Run(sp => service(sp).ListAsync(new JobApplicationQuery { Sort = ApplicationSort.Title, Descending = true, PageSize = 2, Page = 2 }));
        Assert.Equal(4, page.Total);
        Assert.Equal(2, page.Items.Count);
        // Descending, ignoring case: Writer, developer lead, Developer, Designer. Page 2 is the last two.
        Assert.Equal(["Developer", "Designer"], page.Items.Select(a => a.JobTitle));
    }

    [Fact]
    public async Task Custom_field_names_stay_unique_per_user_even_though_the_database_cannot_see_them()
    {
        var service = (IServiceProvider sp) => sp.GetRequiredService<CustomFieldService>();
        await Run(sp => service(sp).CreateAsync(new CustomFieldInput { Name = "Salary Goal" }));

        var clash = await Assert.ThrowsAsync<System.ComponentModel.DataAnnotations.ValidationException>(() =>
            Run(sp => service(sp).CreateAsync(new CustomFieldInput { Name = "salary goal" })));
        Assert.Contains("already have", clash.Message, StringComparison.Ordinal);

        var other = await _h.CreateUserAsync();
        await Run(sp => service(sp).CreateAsync(new CustomFieldInput { Name = "Salary Goal" }), other);
    }

    [Fact]
    public async Task Deleting_a_custom_field_removes_its_encrypted_values_from_applications()
    {
        var fields = (IServiceProvider sp) => sp.GetRequiredService<CustomFieldService>();
        var keep = await Run(sp => fields(sp).CreateAsync(new CustomFieldInput { Name = "Keep me" }));
        var drop = await Run(sp => fields(sp).CreateAsync(new CustomFieldInput { Name = "Drop me" }));
        var input = TenantHarness.SampleApplication();
        input.CustomFields[keep.Id] = "kept value";
        input.CustomFields[drop.Id] = "dropped value";
        var app = await Run(sp => sp.GetRequiredService<JobApplicationService>().CreateAsync(input));

        Assert.True(await Run(sp => fields(sp).DeleteAsync(drop.Id)));

        var loaded = (await Run(sp => sp.GetRequiredService<JobApplicationService>().GetAsync(app.Id)))!;
        Assert.Contains("kept value", loaded.CustomFieldsJson, StringComparison.Ordinal);
        Assert.DoesNotContain("dropped value", loaded.CustomFieldsJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rows_from_before_encryption_are_encrypted_when_the_vault_is_set_up_and_nothing_is_lost()
    {
        var user = await _h.CreateUserAsync();
        _h.VaultKeys.Keys.Remove(user); // an old account: no key, rows written in plain text
        var app = Guid.NewGuid();
        var contact = Guid.NewGuid();
        var interaction = Guid.NewGuid();
        var definition = Guid.NewGuid();
        var u = ("@u", (object)user);
        await RawDb.ExecuteAsync(db.ConnectionString,
            "INSERT INTO JobApplications (Id, UserId, Company, JobTitle, PostingUrl, Source, Location, EmploymentType, WorkArrangement, PayMin, PayMax, PayPeriod, PayCurrency, Status, Notes, CreatedAt, UpdatedAt, StatusChangedAt) " +
            "VALUES (@id, @u, 'Legacyplain Corp Mz9', 'Legacy Title Mz9', 'https://legacy.example/mz9', 'LegacySource Mz9', 'Legacytown Mz9', 'FullTime', 'Remote', 61234.5, 71234, 'Yearly', 'USD', 'Applied', 'legacy notes Mz9', NOW(6), NOW(6), NOW(6))",
            ("@id", app.ToString()), u);
        await RawDb.ExecuteAsync(db.ConnectionString,
            "INSERT INTO Contacts (Id, UserId, JobApplicationId, Name, Email, CreatedAt) VALUES (@id, @u, @a, 'Legacy Person Mz9', 'legacy.mz9@example.test', NOW(6))",
            ("@id", contact.ToString()), u, ("@a", app.ToString()));
        await RawDb.ExecuteAsync(db.ConnectionString,
            "INSERT INTO Interactions (Id, UserId, JobApplicationId, OccurredAt, Type, Summary, CreatedAt) VALUES (@id, @u, @a, NOW(6), 'Note', 'legacy summary Mz9', NOW(6))",
            ("@id", interaction.ToString()), u, ("@a", app.ToString()));
        await RawDb.ExecuteAsync(db.ConnectionString,
            "INSERT INTO CustomFieldDefinitions (Id, UserId, Name, Type, CreatedAt) VALUES (@id, @u, 'Legacy Field Mz9', 'Text', NOW(6))",
            ("@id", definition.ToString()), u);
        Assert.Contains("Legacyplain Corp Mz9", await RawDb.DumpEverythingAsync(db.ConnectionString), StringComparison.Ordinal);

        // Setting up the vault converts them.
        var pending = await _h.AsAsync(user, async sp =>
        {
            var vaults = sp.GetRequiredService<JobTracker.Application.Vault.VaultService>();
            var p = vaults.PrepareSetup(user, "a long legacy passphrase", tracksPassword: false);
            await vaults.CommitSetupAsync(p);
            return p;
        });
        _h.VaultKeys.Keys[user] = pending.DataKey!;

        var dump = await RawDb.DumpEverythingAsync(db.ConnectionString);
        foreach (var leaked in new[] { "Legacyplain Corp Mz9", "Legacy Title Mz9", "legacy.mz9@example.test", "Legacy Person Mz9", "legacy summary Mz9", "Legacy Field Mz9", "legacy notes Mz9", "LegacySource Mz9", "Legacytown Mz9", "61234" })
        {
            Assert.DoesNotContain(leaked, dump, StringComparison.Ordinal);
        }

        var loaded = (await _h.AsAsync(user, sp => sp.GetRequiredService<JobApplicationService>().GetAsync(app)))!;
        Assert.Equal("Legacyplain Corp Mz9", loaded.Company);
        Assert.Equal("legacy notes Mz9", loaded.Notes);
        Assert.Equal(61234.5m, loaded.PayMin);
        Assert.Equal(71234m, loaded.PayMax);
        Assert.Equal("Legacy Person Mz9", Assert.Single(loaded.Contacts).Name);
        Assert.Equal("legacy summary Mz9", Assert.Single(loaded.Interactions).Summary);
        Assert.Equal("Legacy Field Mz9", Assert.Single(await _h.AsAsync(user, sp => sp.GetRequiredService<CustomFieldService>().ListAsync())).Name);
        var legacyPay = (await RawDb.QueryAsync(db.ConnectionString, "SELECT PayMin, PayMax FROM JobApplications WHERE Id = @id", ("@id", app.ToString()))).Single();
        Assert.Null(legacyPay[0]);
        Assert.Null(legacyPay[1]);
    }
}
