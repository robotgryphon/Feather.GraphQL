namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>A queried type naming a converter nothing can build.</summary>
public class Sealed
{
    public string Label { get; set; } = "";

    public Locked Lock { get; set; } = new();
}