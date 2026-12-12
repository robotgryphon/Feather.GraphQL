namespace Feather.GraphQL.Tests.Models.People;

/// <summary>What a projection narrows a person to.</summary>
public class NameOnly
{
    public required string Name { get; init; }
}