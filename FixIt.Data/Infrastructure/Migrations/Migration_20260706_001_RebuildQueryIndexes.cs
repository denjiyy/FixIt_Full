using MongoDB.Bson;
using MongoDB.Driver;

namespace FixIt.Data.Infrastructure.Migrations;

/// <summary>
/// Drops the mistargeted indexes from migration 20240101_001 and creates the
/// sort/lookup indexes the query paths actually need.
///
/// Background: 20240101_001 indexed camelCase field names ("cityId",
/// "createdDate", ...) but documents store PascalCase element names — those
/// indexes matched nothing. The startup configuration classes
/// (IssueConfiguration, CommentConfiguration, TagConfiguration, ...) already
/// maintain correctly-cased indexes for geo/text/city-status/reporter/votes,
/// so this migration only adds what they don't cover:
///
///   issues — the activity/score/view sort orders used by the browse feeds
///            (sorting moved into MongoDB; see IssueService.GetSortKeys), and
///            the heatmap's per-city CreatedAt range scan
///   viewEvents — the 24h duplicate-view window check on every detail render
///   reputationTransactions — period leaderboard regeneration scans
///   hazards — active-hazard queries per city
///   tags — the popular-tags sort (IsApproved + UsageCount)
///
/// Each index is created individually: createIndexes is all-or-nothing per
/// command, so batching would let one conflict silently skip the rest.
/// Idempotent: recreating an identical index is a no-op; drops ignore
/// missing indexes and collections.
/// </summary>
public class Migration_20260706_001_RebuildQueryIndexes : IMigration
{
    public string Version => "20260706_001";

    public string Description => "Drop mistargeted camelCase indexes and add sort indexes for browse feeds, view tracking, leaderboards, hazards, and popular tags";

    public async Task UpAsync(IMongoDatabase database)
    {
        var issues = database.GetCollection<BsonDocument>("issues");

        // Remove the wrong-case indexes from migration 20240101_001. Names are
        // the Mongo defaults derived from their key patterns.
        await DropIndexIfExistsAsync(issues, "cityId_1");
        await DropIndexIfExistsAsync(issues, "category_1");
        await DropIndexIfExistsAsync(issues, "location_2dsphere");
        await DropIndexIfExistsAsync(issues, "status_1_createdDate_1");
        await DropIndexIfExistsAsync(database.GetCollection<BsonDocument>("comments"), "issueId_1");
        await DropIndexIfExistsAsync(database.GetCollection<BsonDocument>("comments"), "authorId_1");

        // City feeds: equality on IsDeleted+CityId, newest-first sort.
        await CreateIndexAsync(issues, Builders<BsonDocument>.IndexKeys
                .Ascending("IsDeleted").Ascending("CityId")
                .Descending("LastActivityAt").Descending("CreatedAt"),
            "ix_issues_city_activity");

        // Global browse feed (Newest).
        await CreateIndexAsync(issues, Builders<BsonDocument>.IndexKeys
                .Ascending("IsDeleted")
                .Descending("LastActivityAt").Descending("CreatedAt"),
            "ix_issues_activity");

        // Global browse feed (MostVoted) + homepage featured issues.
        await CreateIndexAsync(issues, Builders<BsonDocument>.IndexKeys
                .Ascending("IsDeleted")
                .Descending("Score").Descending("Upvotes"),
            "ix_issues_score");

        // Global browse feed (MostViewed).
        await CreateIndexAsync(issues, Builders<BsonDocument>.IndexKeys
                .Ascending("IsDeleted")
                .Descending("ViewCount"),
            "ix_issues_views");

        // Heatmap date-range aggregation per city.
        await CreateIndexAsync(issues, Builders<BsonDocument>.IndexKeys
                .Ascending("CityId").Ascending("IsDeleted").Ascending("CreatedAt"),
            "ix_issues_city_created");

        // 24h duplicate-view window per issue.
        var viewEvents = database.GetCollection<BsonDocument>("viewEvents");
        await CreateIndexAsync(viewEvents, Builders<BsonDocument>.IndexKeys
                .Ascending("IssueId").Descending("ViewedAt"),
            "ix_viewevents_issue_viewedat");

        // Weekly/monthly leaderboard regeneration scans by period.
        var reputationTransactions = database.GetCollection<BsonDocument>("reputationTransactions");
        await CreateIndexAsync(reputationTransactions,
            Builders<BsonDocument>.IndexKeys.Descending("CreatedAt"), "ix_reptx_createdat");
        await CreateIndexAsync(reputationTransactions,
            Builders<BsonDocument>.IndexKeys.Ascending("UserId"), "ix_reptx_user");

        // Active-hazard queries per city.
        var hazards = database.GetCollection<BsonDocument>("hazards");
        await CreateIndexAsync(hazards, Builders<BsonDocument>.IndexKeys
                .Ascending("CityId").Ascending("IsDeleted").Ascending("IsResolved"),
            "ix_hazards_city_active");

        // Popular-tags listing (sorted DB-side in TagService).
        var tags = database.GetCollection<BsonDocument>("tags");
        await CreateIndexAsync(tags, Builders<BsonDocument>.IndexKeys
                .Ascending("IsApproved").Descending("UsageCount").Descending("CreatedAt"),
            "ix_tags_popular");

        Console.WriteLine("[Migration 20260706_001] Rebuilt query indexes with correct field casing.");
    }

    private static async Task CreateIndexAsync(
        IMongoCollection<BsonDocument> collection,
        IndexKeysDefinition<BsonDocument> keys,
        string name)
    {
        try
        {
            await collection.Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(
                keys, new CreateIndexOptions { Name = name }));
        }
        catch (MongoCommandException ex) when (ex.Code == 68 || ex.Code == 85 || ex.Code == 86)
        {
            // 68 IndexAlreadyExists, 85 IndexOptionsConflict, 86 IndexKeySpecsConflict:
            // an equivalent index already exists (e.g. maintained by the startup
            // configuration classes) — leave it alone.
            Console.WriteLine($"[Migration 20260706_001] Skipped '{name}': {ex.CodeName}.");
        }
    }

    private static async Task DropIndexIfExistsAsync(
        IMongoCollection<BsonDocument> collection,
        string indexName)
    {
        try
        {
            await collection.Indexes.DropOneAsync(indexName);
        }
        catch (MongoCommandException ex) when (ex.Code == 27 || ex.CodeName == "IndexNotFound" || ex.CodeName == "NamespaceNotFound")
        {
            // Index or collection doesn't exist (fresh database or already dropped).
        }
    }
}
