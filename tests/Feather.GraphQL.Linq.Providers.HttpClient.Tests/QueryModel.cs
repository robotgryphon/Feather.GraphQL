namespace Feather.GraphQL.Linq.Providers.Tests;

/// <summary>A plain POCO. How it is queried is said at the call site.</summary>
public class Person
{
    public required string Name { get; init; }
    public int Age { get; init; }
}

/// <summary>A type holding a set of scalars, for the set predicates.</summary>
public class Article
{
    public required string Title { get; init; }
    public System.Collections.Frozen.FrozenSet<string> Tags { get; init; } = System.Collections.Frozen.FrozenSet<string>.Empty;
}

/// <summary>
/// A type with members a reply cannot fill: a computed property and a get-only collection. Neither
/// is a field, so neither is asked for or read.
/// </summary>
public class Listing
{
    public string Title { get; set; } = "";
    public string Shouted => Title.ToUpperInvariant();
    public List<string> Notes { get; } = [];
}
