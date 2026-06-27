using Xunit;

namespace FixIt.Tests.Integration;

/// <summary>
/// Marker for the single, non-parallel collection that owns every container-backed
/// test: the <see cref="IntegrationTestFixture"/>-based integration tests plus the
/// migration tests that start their own Mongo testcontainer.
///
/// Why non-parallel: <see cref="IntegrationTestFixture"/> configures the app under
/// test by setting <b>process-global</b> environment variables (MONGODB_URI,
/// MONGODB_DATABASE, ...) because Program.cs reads configuration eagerly during
/// service registration. Process env vars are shared across the whole test process,
/// so when xUnit runs these classes in parallel (its default) their fixtures
/// overwrite each other's connection strings — most WebApplicationFactory builds
/// then point at the wrong (or already-disposed) container, throw, and the affected
/// classes silently skip via <see cref="IntegrationTestFixture.IsAvailable"/>. That
/// non-determinism is what made measured coverage look ~20% instead of ~40%.
///
/// Grouping these classes into one collection with parallelization disabled makes
/// each class's container + WebApplicationFactory lifecycle complete before the next
/// begins, so the global env vars are never contended (and we never start one Mongo
/// container per class at once). Unit tests keep running in parallel.
///
/// This is the pragmatic fix; the deeper fix would be to stop mutating process-global
/// state in the fixture (e.g. a shared <c>ICollectionFixture</c> container), but that
/// trades away the per-class fresh-database isolation this suite relies on.
/// </summary>
[CollectionDefinition(IntegrationCollection.Name, DisableParallelization = true)]
public sealed class IntegrationCollection
{
    public const string Name = "ContainerBacked (non-parallel)";
}
