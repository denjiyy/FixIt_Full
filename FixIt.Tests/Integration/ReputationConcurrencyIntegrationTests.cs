using FixIt.Models.Gamification;
using FixIt.Models.Users;
using FixIt.Services.Gamification;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace FixIt.Tests.Integration;

/// <summary>
/// Regression coverage for the reputation lost-update bug: AddPointsAsync used
/// to read the reputation document, mutate it in memory, and write the whole
/// document back. Concurrent awards raced on that window, so some increments
/// simply vanished ("losing reputation points"), and achievement grants could
/// be duplicated or clobbered. The pipeline now uses atomic $inc / guarded
/// $push updates, which these tests verify against a real MongoDB.
/// </summary>
[Collection(IntegrationCollection.Name)]
public class ReputationConcurrencyIntegrationTests : IClassFixture<IntegrationTestFixture>
{
    private readonly IntegrationTestFixture _fixture;

    public ReputationConcurrencyIntegrationTests(IntegrationTestFixture fixture)
    {
        _fixture = fixture;
    }

    private void RequireDocker() => Skip.IfNot(_fixture.IsAvailable,
        $"Docker testcontainer unavailable. {_fixture.UnavailabilityReason ?? "(no reason captured)"}");

    [SkippableFact]
    public async Task ParallelAwards_LoseNoPoints_AndAwardAchievementsExactlyOnce()
    {
        RequireDocker();

        // A real user so the achievements pass (VerifiedCitizen requires a
        // confirmed email) and the ApplicationUser snapshot sync have a target.
        var (email, _) = await _fixture.ProvisionRegularUserAsync(
            email: $"reputation-race-{Guid.NewGuid():N}@fixit.test");

        string userId;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            Assert.NotNull(user);
            userId = user!.Id.ToString();
        }

        // 20 concurrent upvote awards, each through its own DI scope (its own
        // service + Mongo session), racing on the same reputation document.
        const int parallelAwards = 20;
        const int pointsPerAward = 2;
        var tasks = Enumerable.Range(0, parallelAwards).Select(async _ =>
        {
            using var scope = _fixture.Factory.Services.CreateScope();
            var reputationService = scope.ServiceProvider.GetRequiredService<IReputationService>();
            await reputationService.AddPointsAsync(userId, pointsPerAward, "received_upvote");
        });

        await Task.WhenAll(tasks);

        using var assertScope = _fixture.Factory.Services.CreateScope();
        var service = assertScope.ServiceProvider.GetRequiredService<IReputationService>();
        var reputation = await service.GetUserReputationAsync(userId);

        Assert.NotNull(reputation);

        // Every one of the 20 increments must have landed...
        Assert.Equal(parallelAwards, reputation!.UpvotesReceived);

        // ...and the only achievement in reach (VerifiedCitizen, +5) must have
        // been granted exactly once despite 20 racing achievement checks.
        var verifiedCitizenBadges = reputation.Achievements.Count(a => a.Type == AchievementType.VerifiedCitizen);
        Assert.Equal(1, verifiedCitizenBadges);
        Assert.Equal(parallelAwards * pointsPerAward + 5, reputation.TotalPoints);

        // 45 points => trust level 1 (Active), reflected in the document.
        Assert.Equal(1, reputation.TrustLevel);
    }

    [SkippableFact]
    public async Task AddPoints_SyncsApplicationUserReputationSnapshot()
    {
        RequireDocker();

        var (email, _) = await _fixture.ProvisionRegularUserAsync(
            email: $"reputation-snapshot-{Guid.NewGuid():N}@fixit.test");

        string userId;
        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var user = await userManager.FindByEmailAsync(email);
            userId = user!.Id.ToString();
        }

        using (var scope = _fixture.Factory.Services.CreateScope())
        {
            var reputationService = scope.ServiceProvider.GetRequiredService<IReputationService>();
            await reputationService.AddPointsAsync(userId, 5, "issue_reported");
        }

        using var verifyScope = _fixture.Factory.Services.CreateScope();
        var verifyUserManager = verifyScope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var verifyService = verifyScope.ServiceProvider.GetRequiredService<IReputationService>();

        var refreshedUser = await verifyUserManager.FindByIdAsync(userId);
        var reputation = await verifyService.GetUserReputationAsync(userId);

        Assert.NotNull(refreshedUser);
        Assert.NotNull(reputation);

        // The denormalized snapshot feeding JWT claims / login payloads /
        // public profiles must match the live reputation totals.
        Assert.Equal(reputation!.TotalPoints, refreshedUser!.ReputationScore);
        Assert.Equal(reputation.TrustLevel, refreshedUser.TrustLevel);
    }
}
