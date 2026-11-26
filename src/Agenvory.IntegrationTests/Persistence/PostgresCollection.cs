namespace Agenvory.IntegrationTests.Persistence;

/// <summary>
/// One shared PostgreSQL fixture for every database test, run without parallelism.
/// </summary>
/// <remarks>
/// A per-class fixture would be wrong twice over: the classes would race to create the
/// test database, and because they share one database, each class's reset would
/// truncate the other's rows mid-test. A collection fixture gives one instance, and
/// disabling parallelism keeps the resets from overlapping.
/// </remarks>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
