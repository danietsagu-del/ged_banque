using Xunit;

namespace ged_banque.Tests.Infrastructure;

/// <summary>Tests of this collection share one database and one host, and run one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class GedCollection : ICollectionFixture<GedFixture>
{
    public const string Name = "ged_banque";
}
