namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>A queried type holding many of something nothing knows how to build.</summary>
public class Hoard
{
    public string Name { get; set; } = "";

    public Sack Tags { get; set; } = new("");
}