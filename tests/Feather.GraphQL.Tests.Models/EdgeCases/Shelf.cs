namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>
/// A type with members a reply cannot fill: a computed property and a get-only collection. Neither
/// is a field, so neither is asked for or read.
/// </summary>
public class Shelf
{
    public string Title { get; set; } = "";
    public string Shouted => Title.ToUpperInvariant();
    public List<string> Notes { get; } = [];
}