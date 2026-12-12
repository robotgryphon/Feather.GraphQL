namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>A type with an object member that may be null, as an optional relationship is.</summary>
public class Province
{
    public string Name { get; set; } = "";
    public Continent? Parent { get; set; }
}