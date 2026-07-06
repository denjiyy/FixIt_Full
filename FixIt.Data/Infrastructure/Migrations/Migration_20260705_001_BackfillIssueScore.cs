using MongoDB.Bson;
using MongoDB.Driver;

namespace FixIt.Data.Infrastructure.Migrations;

/// <summary>
/// Backfills the denormalized <c>Score</c> field (Upvotes - Downvotes) on every
/// issue document. The field was introduced so "most voted" listings can sort
/// in MongoDB instead of re-ordering only the current page in memory; documents
/// created before the field existed deserialize it as 0, which would rank them
/// below every new issue regardless of their votes.
///
/// Idempotent: recomputing Upvotes - Downvotes yields the same value on every
/// run, and vote mutations keep the field current afterwards.
/// </summary>
public class Migration_20260705_001_BackfillIssueScore : IMigration
{
    public string Version => "20260705_001";

    public string Description => "Backfill denormalized issue Score (Upvotes - Downvotes) for database-side vote sorting";

    public async Task UpAsync(IMongoDatabase database)
    {
        var issues = database.GetCollection<BsonDocument>("issues");

        // Aggregation-pipeline update: compute the score from the existing
        // counters server-side, treating missing counters as 0.
        var pipeline = Builders<BsonDocument>.Update.Pipeline(
            PipelineDefinition<BsonDocument, BsonDocument>.Create(
                new BsonDocument("$set", new BsonDocument("Score", new BsonDocument("$subtract", new BsonArray
                {
                    new BsonDocument("$ifNull", new BsonArray { "$Upvotes", 0 }),
                    new BsonDocument("$ifNull", new BsonArray { "$Downvotes", 0 })
                })))));

        var result = await issues.UpdateManyAsync(FilterDefinition<BsonDocument>.Empty, pipeline);
        Console.WriteLine($"[Migration 20260705_001] Backfilled Score on {result.ModifiedCount} issue(s).");
    }
}
