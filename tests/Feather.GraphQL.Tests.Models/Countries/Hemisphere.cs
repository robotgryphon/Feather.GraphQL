namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>
/// A queried type two collections deep, so a projection has something real to flatten.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus for the same reason the rest of these are: the
/// document tests compare the corpus byte for byte.
/// </remarks>
public class Hemisphere
{
    public string Name { get; set; } = "";

    public Continent[] Continents { get; set; } = [];
}