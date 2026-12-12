namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>The model the corpus queries over, shared by both halves of every comparison.</summary>
public class Country
{
    public string Name { get; set; } = "";
    public string Code { get; set; } = "";
    public Continent Continent { get; set; } = new();
}
