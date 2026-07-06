using FixIt.Data.Repository.Contracts;
using FixIt.Models.Gamification;
using FixIt.Models.Users;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using MongoDB.Driver;

namespace FixIt.Services.Gamification;

/// <summary>
/// Service for managing user reputation and achievements
/// </summary>
public interface IReputationService
{
    Task<UserReputation> GetOrCreateUserReputationAsync(string userId);
    Task<UserReputation?> GetUserReputationAsync(string userId);
    Task AddPointsAsync(string userId, int points, string reason, string? issueId = null, string? commentId = null);
    Task CheckAndAwardAchievementsAsync(string userId);
    Task<List<LeaderboardEntry>> GetLeaderboardAsync(LeaderboardPeriod period, int take = 10);
    Task<LeaderboardEntry?> GetUserLeaderboardRankAsync(string userId, LeaderboardPeriod period);
    Task UpdateTrustLevelAsync(string userId);
    Task RegenerateWeeklyLeaderboardAsync();
    Task RegenerateMonthlyLeaderboardAsync();
    Task RegenerateAllTimeLeaderboardAsync();
}

public class ReputationService : IReputationService
{
    private sealed record LeaderboardCandidate(string UserId, int Points);

    private readonly IRepository<UserReputation> _reputationRepository;
    private readonly IRepository<ReputationTransaction> _transactionRepository;
    private readonly IRepository<LeaderboardEntry> _leaderboardRepository;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ILogger<ReputationService> _logger;

    public ReputationService(
        IRepository<UserReputation> reputationRepository,
        IRepository<ReputationTransaction> transactionRepository,
        IRepository<LeaderboardEntry> leaderboardRepository,
        UserManager<ApplicationUser> userManager,
        ILogger<ReputationService> logger)
    {
        _reputationRepository = reputationRepository;
        _transactionRepository = transactionRepository;
        _leaderboardRepository = leaderboardRepository;
        _userManager = userManager;
        _logger = logger;
    }

    /// <summary>
    /// Gets user's reputation or creates a new one if doesn't exist.
    /// Implemented as an atomic upsert: two concurrent callers for the same
    /// user cannot race into a duplicate-key insert failure.
    /// </summary>
    public async Task<UserReputation> GetOrCreateUserReputationAsync(string userId)
    {
        var reputation = await _reputationRepository.FindOneAndUpdateAsync(
            r => r.Id == userId,
            update => update
                .SetOnInsert(r => r.UserId, userId)
                .SetOnInsert(r => r.TotalPoints, 0)
                .SetOnInsert(r => r.TrustLevel, 0)
                .SetOnInsert(r => r.CreatedAt, DateTime.UtcNow)
                .SetOnInsert(r => r.LastUpdatedAt, DateTime.UtcNow),
            upsert: true);

        return reputation!;
    }

    /// <summary>
    /// Gets user's reputation
    /// </summary>
    public async Task<UserReputation?> GetUserReputationAsync(string userId)
    {
        return await _reputationRepository.GetByIdAsync(userId);
    }

    /// <summary>
    /// Adds reputation points to a user.
    ///
    /// The whole pipeline is built from atomic Mongo updates ($inc / guarded
    /// $push) rather than read-modify-replace. Two awards landing at the same
    /// time previously read the same TotalPoints and each wrote back its own
    /// full document, silently losing one increment (and sometimes freshly
    /// awarded achievements) — users watched reputation points disappear.
    /// </summary>
    public async Task AddPointsAsync(string userId, int points, string reason, string? issueId = null, string? commentId = null)
    {
        // Record the transaction (append-only, so ordering is uncritical)
        var transaction = new ReputationTransaction
        {
            UserId = userId,
            Points = points,
            Reason = reason,
            RelatedIssueId = issueId,
            RelatedCommentId = commentId
        };
        await _transactionRepository.InsertAsync(transaction);

        // Apply the award atomically; the upsert also covers first-ever awards
        // without a separate racy get-or-create round trip.
        await _reputationRepository.FindOneAndUpdateAsync(
            r => r.Id == userId,
            update =>
            {
                var definition = update
                    .Inc(r => r.TotalPoints, points)
                    .Set(r => r.LastUpdatedAt, DateTime.UtcNow)
                    .SetOnInsert(r => r.UserId, userId)
                    .SetOnInsert(r => r.TrustLevel, 0)
                    .SetOnInsert(r => r.CreatedAt, DateTime.UtcNow);

                return reason switch
                {
                    "issue_reported" => definition.Inc(r => r.IssuesReported, 1),
                    "comment_posted" => definition.Inc(r => r.CommentsPosted, 1),
                    "received_upvote" => definition.Inc(r => r.UpvotesReceived, 1),
                    "issue_resolved" => definition.Inc(r => r.IssuesResolved, 1),
                    // "issue_confirmed" / "hazard_confirmed" award points only
                    _ => definition
                };
            },
            upsert: true);

        // Grant any achievements the new totals unlock, then sync the trust
        // level and the denormalized ApplicationUser snapshot.
        await CheckAndAwardAchievementsAsync(userId);
        await UpdateTrustLevelAsync(userId);

        _logger.LogInformation(
            "Added {Points} points to user {UserId} for reason {Reason}",
            points,
            userId,
            reason);
    }

    /// <summary>
    /// Checks and awards achievements if user qualifies
    /// </summary>
    public async Task CheckAndAwardAchievementsAsync(string userId)
    {
        var reputation = await GetUserReputationAsync(userId);
        if (reputation == null) return;

        var existingAchievementTypes = reputation.Achievements.Select(a => a.Type).ToList();

        // Check each achievement condition
        var achievementsToAdd = new List<Achievement>();

        // First Reporter (1 issue reported)
        if (reputation.IssuesReported >= 1 && !existingAchievementTypes.Contains(AchievementType.FirstReporter))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.FirstReporter, "First Reporter", "Reported your first issue", 10));
        }

        // Helpful Commenter (5 comments)
        if (reputation.CommentsPosted >= 5 && !existingAchievementTypes.Contains(AchievementType.HelpfulCommenteer))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.HelpfulCommenteer, "Helpful Commenter", "Posted 5 helpful comments", 15));
        }

        // Community Helper (10 comments)
        if (reputation.CommentsPosted >= 10 && !existingAchievementTypes.Contains(AchievementType.CommunityHelper))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.CommunityHelper, "Community Helper", "Posted 10+ helpful comments", 25));
        }

        // Issue Solver (1 issue resolved)
        if (reputation.IssuesResolved >= 1 && !existingAchievementTypes.Contains(AchievementType.IssueSolver))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.IssueSolver, "Issue Solver", "Your report led to an issue being resolved", 30));
        }

        // Civic Contributor (50 points)
        if (reputation.TotalPoints >= 50 && !existingAchievementTypes.Contains(AchievementType.CivicContributor))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.CivicContributor, "Civic Contributor", "Earned 50+ reputation points", 20));
        }

        // Community Champion (150 points)
        if (reputation.TotalPoints >= 150 && !existingAchievementTypes.Contains(AchievementType.CommunityChampion))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.CommunityChampion, "Community Champion", "Earned 150+ reputation points", 30));
        }

        // Civic Leader (300+ points)
        if (reputation.TotalPoints >= 300 && !existingAchievementTypes.Contains(AchievementType.CivicLeader))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.CivicLeader, "Civic Leader", "Earned 300+ reputation points", 50));
        }

        // Verified Citizen
        var user = await _userManager.FindByIdAsync(userId);
        if (user?.EmailConfirmed == true && !existingAchievementTypes.Contains(AchievementType.VerifiedCitizen))
        {
            achievementsToAdd.Add(CreateAchievement(AchievementType.VerifiedCitizen, "Verified Citizen", "Verified your email address", 5));
        }

        // Grant each achievement with a guarded atomic update: the filter only
        // matches while the achievement is still absent, so concurrent callers
        // can't double-award it, and $inc/$push can't clobber points that other
        // writers add in parallel (unlike the previous whole-document replace).
        var awardedCount = 0;
        foreach (var achievement in achievementsToAdd)
        {
            var awardedType = achievement.Type;
            var updated = await _reputationRepository.FindOneAndUpdateAsync(
                r => r.Id == userId && !r.Achievements.Any(a => a.Type == awardedType),
                update => update
                    .Push(r => r.Achievements, achievement)
                    .Inc(r => r.TotalPoints, achievement.PointsReward)
                    .Set(r => r.LastUpdatedAt, DateTime.UtcNow));

            if (updated != null)
            {
                awardedCount++;
            }
        }

        if (awardedCount > 0)
        {
            _logger.LogInformation(
                "Awarded {AchievementCount} new achievements to user {UserId}",
                awardedCount,
                userId);
        }
    }

    /// <summary>
    /// Recomputes the user's trust level from their current points and syncs
    /// the denormalized snapshot on ApplicationUser (trust level + reputation
    /// score, which feed JWT claims, login payloads, and public profiles).
    /// </summary>
    public async Task UpdateTrustLevelAsync(string userId)
    {
        var reputation = await GetUserReputationAsync(userId);
        if (reputation == null) return;

        int newTrustLevel = reputation.TotalPoints switch
        {
            < 11 => 0,      // New (0-10 pts)
            < 51 => 1,      // Active (11-50 pts)
            < 151 => 2,     // Trusted (51-150 pts)
            _ => 3          // Leader (150+ pts)
        };

        if (newTrustLevel != reputation.TrustLevel)
        {
            // $set only the trust level; a whole-document replace here could
            // undo points a concurrent award just added.
            await _reputationRepository.FindOneAndUpdateAsync(
                r => r.Id == userId,
                update => update.Set(r => r.TrustLevel, newTrustLevel));

            _logger.LogInformation(
                "Updated user {UserId} trust level to {TrustLevel}",
                userId,
                newTrustLevel);
        }

        // Keep the ApplicationUser snapshot in sync. Before this sync existed
        // the score shown in tokens and profiles stayed frozen at its initial
        // value — reputation the user earned looked lost.
        var user = await _userManager.FindByIdAsync(userId);
        if (user != null && (user.TrustLevel != newTrustLevel || user.ReputationScore != reputation.TotalPoints))
        {
            user.TrustLevel = newTrustLevel;
            user.ReputationScore = reputation.TotalPoints;
            await _userManager.UpdateAsync(user);
        }
    }

    /// <summary>
    /// Gets the leaderboard for a specific period
    /// </summary>
    public async Task<List<LeaderboardEntry>> GetLeaderboardAsync(LeaderboardPeriod period, int take = 10)
    {
        var leaderboard = await _leaderboardRepository.FindAsync(e => e.Period == period);
        
        return leaderboard
            .OrderBy(e => e.Rank)
            .Take(take)
            .ToList();
    }

    /// <summary>
    /// Gets a user's leaderboard rank for a specific period
    /// </summary>
    public async Task<LeaderboardEntry?> GetUserLeaderboardRankAsync(string userId, LeaderboardPeriod period)
    {
        var leaderboard = await _leaderboardRepository.FindAsync(e => e.UserId == userId && e.Period == period);
        
        return leaderboard.FirstOrDefault();
    }

    /// <summary>
    /// Regenerates the weekly leaderboard
    /// </summary>
    public async Task RegenerateWeeklyLeaderboardAsync()
    {
        await RegenerateLeaderboardAsync(LeaderboardPeriod.Weekly, DateTime.UtcNow.AddDays(-7));
    }

    /// <summary>
    /// Regenerates the monthly leaderboard
    /// </summary>
    public async Task RegenerateMonthlyLeaderboardAsync()
    {
        await RegenerateLeaderboardAsync(LeaderboardPeriod.Monthly, DateTime.UtcNow.AddMonths(-1));
    }

    /// <summary>
    /// Regenerates the all-time leaderboard
    /// </summary>
    public async Task RegenerateAllTimeLeaderboardAsync()
    {
        await RegenerateLeaderboardAsync(LeaderboardPeriod.AllTime, DateTime.MinValue);
    }

    /// <summary>
    /// Internal method to regenerate leaderboard for a period
    /// </summary>
    private async Task RegenerateLeaderboardAsync(LeaderboardPeriod period, DateTime sinceDate)
    {
        List<LeaderboardCandidate> entries;

        if (period == LeaderboardPeriod.AllTime)
        {
            // For AllTime, use UserReputation.TotalPoints directly (more reliable than summing transactions)
            var allReputations = await _reputationRepository.FindAsync(r => r.TotalPoints > 0);
            entries = allReputations
                .Where(r => !string.IsNullOrWhiteSpace(r.UserId))
                .Select(r => new LeaderboardCandidate(r.UserId, r.TotalPoints))
                .OrderByDescending(r => r.Points)
                .ThenBy(r => r.UserId, StringComparer.Ordinal)
                .ToList();
        }
        else
        {
            // For Weekly/Monthly, use points earned in the specific period from transactions
            var transactions = await _transactionRepository.FindAsync(t => t.CreatedAt >= sinceDate);
            entries = transactions
                .Where(t => !string.IsNullOrWhiteSpace(t.UserId))
                .GroupBy(t => t.UserId)
                .Select(g => new LeaderboardCandidate(g.Key, g.Sum(t => t.Points)))
                .OrderByDescending(x => x.Points)
                .ThenBy(x => x.UserId, StringComparer.Ordinal)
                .ToList();
        }

        // Clear old leaderboard entries for this period
        var oldEntries = await _leaderboardRepository.FindAsync(e => e.Period == period);
        var entriesToRemove = oldEntries.ToList();
        foreach (var entry in entriesToRemove)
        {
            await _leaderboardRepository.DeleteAsync(entry.Id);
        }

        // Create new leaderboard entries
        var newEntries = new List<LeaderboardEntry>();
        var rank = 1;
        foreach (var entry in entries)
        {
            var user = await _userManager.FindByIdAsync(entry.UserId);
            var userReputation = await GetUserReputationAsync(entry.UserId);
            
            if (user != null)
            {
                newEntries.Add(new LeaderboardEntry
                {
                    UserId = entry.UserId,
                    UserDisplayName = user.DisplayName,
                    UserAvatarId = user.AvatarMediaId,
                    Points = entry.Points,
                    Rank = rank++,
                    TrustLevel = userReputation?.TrustLevel ?? 0,
                    Period = period
                });
            }
        }

        // Save new leaderboard entries
        foreach (var entry in newEntries)
        {
            await _leaderboardRepository.InsertAsync(entry);
        }

        _logger.LogInformation(
            "Regenerated {LeaderboardPeriod} leaderboard with {EntryCount} entries",
            period,
            newEntries.Count);
    }

    /// <summary>
    /// Helper method to create an achievement
    /// </summary>
    private static Achievement CreateAchievement(AchievementType type, string name, string description, int points = 0)
    {
        return new Achievement
        {
            Type = type,
            Name = name,
            Description = description,
            PointsReward = points,
            EarnedAt = DateTime.UtcNow
        };
    }
}
