namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>The same shape with no converter on it, so it stays an object.</summary>
public class Place
{
    public string City { get; set; } = "";

    public string Country { get; set; } = "";
}