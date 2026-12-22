namespace Feather.GraphQL.Tests.Models.Bookstore;

/// <summary>A book as a shelf label has it, its tags a set.</summary>
public sealed class Shelved
{
    public string Title { get; set; } = "";
    public HashSet<string> Tags { get; set; } = [];
}
