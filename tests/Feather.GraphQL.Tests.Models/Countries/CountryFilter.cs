namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>The server's filter input, whose shape is not the element's.</summary>
public class CountryFilter
{
    public string Continent { get; set; } = "";
}