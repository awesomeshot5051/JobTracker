using JobTracker.Data;
using JobTracker.Data.Extensions;
using JobTracker.Data.Identity;
using JobTracker.Tests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace JobTracker.Tests;

/// <summary>Proves the Identity passkey table works on MariaDB with the JSON-string mapping override.</summary>
[Collection(MariaDbCollection.Name)]
public sealed class PasskeyStorageTests(MariaDbFixture db)
{
    [Fact]
    public async Task Passkey_data_round_trips_including_transports()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddJobTrackerData(db.ConnectionString);
        await using var provider = services.BuildServiceProvider();

        var userId = Guid.NewGuid().ToString();
        var credentialId = new byte[] { 1, 2, 3, 4, 5 };

        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            context.Users.Add(new ApplicationUser { Id = userId, UserName = $"{userId}@example.test", Email = $"{userId}@example.test" });
            context.UserPasskeys.Add(new IdentityUserPasskey<string>
            {
                UserId = userId,
                CredentialId = credentialId,
                Data = new IdentityPasskeyData
                {
                    PublicKey = [9, 9, 9],
                    Name = "laptop",
                    CreatedAt = DateTimeOffset.UtcNow,
                    SignCount = 3,
                    Transports = ["usb", "internal"],
                    IsUserVerified = true,
                    IsBackupEligible = true,
                    AttestationObject = [4],
                    ClientDataJson = [5],
                },
            });
            await context.SaveChangesAsync();
        }

        await using (var scope = provider.CreateAsyncScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var stored = await context.UserPasskeys.AsNoTracking().SingleAsync(p => p.UserId == userId);
            Assert.Equal(credentialId, stored.CredentialId);
            Assert.Equal("laptop", stored.Data.Name);
            Assert.Equal(3u, stored.Data.SignCount);
            Assert.Equal(["usb", "internal"], stored.Data.Transports!);
            Assert.True(stored.Data.IsUserVerified);
            Assert.Equal(new byte[] { 9, 9, 9 }, stored.Data.PublicKey);
        }
    }
}
