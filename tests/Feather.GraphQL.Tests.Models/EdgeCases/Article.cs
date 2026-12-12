namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>A type holding a set of scalars, for the set predicates.</summary>
public class Article
{
    public string Title { get; set; } = "";
    public System.Collections.Frozen.FrozenSet<string> Tags { get; set; } = System.Collections.Frozen.FrozenSet<string>.Empty;
}