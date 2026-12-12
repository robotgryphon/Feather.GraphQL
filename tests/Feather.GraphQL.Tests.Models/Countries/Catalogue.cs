namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>A queried type whose collections are read-only, which is the shape this prefers.</summary>
public class Catalogue
{
    public string Name { get; set; } = "";

    public System.Collections.Generic.IReadOnlyCollection<Country> Entries { get; set; } = [];
}