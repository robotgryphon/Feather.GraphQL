namespace Feather.GraphQL.Linq.Compiler.Tests.Base;

/// <summary>The model the corpus queries over, shared by both halves of every comparison.</summary>
public class Country
{
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public Continent Continent { get; set; } = new();
}

/// <summary>The server's filter input, whose shape is not the element's.</summary>
public class CountryFilter
{
    public string Continent { get; set; } = "";
}

/// <summary>
/// A filter over a value whose schema name cannot be guessed.
/// </summary>
/// <remarks>
/// <c>char</c> is a schema's choice between a one-character <c>String</c> and a number, and
/// <see cref="Feather.GraphQL.Linq.Compiler.GraphQLTypeFacts.ScalarName"/> declines to make it.
/// A filter over one therefore stays in a variable of the filter input's own type, where nothing
/// has to name the value at all.
/// </remarks>
public class InitialFilter
{
    public char Initial { get; set; }
}

/// <inheritdoc cref="Country"/>
/// <remarks>
/// Holds many of something, so a projection has a nested sequence to reach into — and one that
/// leads back to the queried type, which is the shape a schema usually has.
/// </remarks>
public class Continent
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public Country[] Countries { get; set; } = [];
}

/// <summary>A type holding a set of scalars, for the set predicates.</summary>
public class Article
{
    public string Title { get; set; } = "";
    public System.Collections.Frozen.FrozenSet<string> Tags { get; set; } = System.Collections.Frozen.FrozenSet<string>.Empty;
}

/// <summary>
/// A type with members a reply cannot fill: a computed property and a get-only collection. Neither
/// is a field, so neither is asked for or read.
/// </summary>
public class Shelf
{
    public string Title { get; set; } = "";
    public string Shouted => Title.ToUpperInvariant();
    public List<string> Notes { get; } = [];
}

/// <summary>A type with an object member that may be null, as an optional relationship is.</summary>
public class Province
{
    public string Name { get; set; } = "";
    public Continent? Parent { get; set; }
}
