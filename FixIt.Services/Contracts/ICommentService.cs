using FixIt.Models.Engagement;

namespace FixIt.Services.Contracts;

/// <summary>
/// Comment CRUD + reactions, extracted from IssueService. Comments are tied to
/// issues (the AddComment path updates the parent issue's counters) but the
/// rest of the comment lifecycle — fetching, soft-delete, likes/dislikes — has
/// no coupling and lives well here on its own.
/// </summary>
public interface ICommentService
{
    Task<Comment> AddCommentAsync(
        string issueId,
        string authorId,
        string text,
        bool isAnonymous = false);

    Task<List<Comment>> GetCommentsForIssueAsync(string issueId);

    /// <summary>
    /// Fetches a single non-deleted comment, verifying it belongs to the given
    /// issue. Returns null when missing, deleted, or attached to another issue.
    /// </summary>
    Task<Comment?> GetCommentAsync(string issueId, string commentId);

    Task DeleteCommentAsync(string issueId, string commentId);

    /// <summary>Likes the comment and returns it with updated reaction sets.</summary>
    Task<Comment> LikeCommentAsync(string issueId, string commentId, string userId);

    /// <summary>Dislikes the comment and returns it with updated reaction sets.</summary>
    Task<Comment> DislikeCommentAsync(string issueId, string commentId, string userId);
}
