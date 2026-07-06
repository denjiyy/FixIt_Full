using System.Linq.Expressions;
using MongoDB.Driver;

namespace FixIt.Data.Repository.Contracts
{
    /// <summary>
    /// A single sort key for repository queries: the property to sort by and
    /// the direction. Multiple keys combine into a stable multi-level sort.
    /// </summary>
    public sealed record SortKey<T>(Expression<Func<T, object>> KeySelector, bool Descending = false);

    public interface IRepository<T> where T : class
    {
        Task<T?> GetByIdAsync(string id);
        Task<IEnumerable<T>> FindAsync(Expression<Func<T, bool>> predicate);
        Task<PagedResult<T>> QueryAsync(Expression<Func<T, bool>> filter, int skip = 0, int limit = 50);

        /// <summary>
        /// Paginated query with a database-side sort. Prefer this overload for
        /// user-facing pagination: the sortless overload returns documents in
        /// unspecified (natural) order, so page boundaries are not stable.
        /// </summary>
        Task<PagedResult<T>> QueryAsync(Expression<Func<T, bool>> filter, int skip, int limit, IReadOnlyList<SortKey<T>> sortKeys);
        Task<T> InsertAsync(T entity);
        Task ReplaceAsync(string id, T entity);
        Task DeleteAsync(string id);
        Task<long> CountAsync(Expression<Func<T, bool>>? predicate = null);

        /// <summary>
        /// Atomically applies a partial update ($inc/$set/$push/...) to the first
        /// document matching <paramref name="filter"/> and returns the document as
        /// it looks AFTER the update, or null when nothing matched (and
        /// <paramref name="upsert"/> is false).
        ///
        /// Use this instead of GetByIdAsync + ReplaceAsync whenever concurrent
        /// writers may touch the same document: the read-modify-replace pattern
        /// loses updates under contention (e.g. reputation counters).
        /// </summary>
        Task<T?> FindOneAndUpdateAsync(
            Expression<Func<T, bool>> filter,
            Func<UpdateDefinitionBuilder<T>, UpdateDefinition<T>> updateFactory,
            bool upsert = false);

        /// <summary>
        /// Server-side distinct values of <paramref name="field"/> across the
        /// documents matching <paramref name="filter"/>. Use for cardinality
        /// questions ("how many cities have issues?") instead of materializing
        /// entire collections in memory.
        /// </summary>
        Task<IReadOnlyList<TField>> DistinctAsync<TField>(
            Expression<Func<T, TField>> field,
            Expression<Func<T, bool>> filter);
    }

    public class PagedResult<T>
    {
        public IEnumerable<T> Items { get; set; } = Array.Empty<T>();
        public long Total { get; set; }
    }
}
