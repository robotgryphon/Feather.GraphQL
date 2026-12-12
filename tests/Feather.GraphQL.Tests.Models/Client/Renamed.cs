namespace Feather.GraphQL.Tests.Models.Client;

/// <summary>What a projection makes up client-side: a type that is not the graph's.</summary>
/// <remarks>
/// Its members are named nothing like the fields they come from. Read into by name this would be
/// nulls; it is the shape a compiled projection has to get right rather than decline, because it
/// is what projecting is for.
/// </remarks>
public class Renamed
{
    public string Title { get; set; } = "";

    public int Years { get; set; }
}