namespace Feather.GraphQL.Tests.Models.People;

/// <summary>An element with a nested object, so a projection has something to reach through.</summary>
/// <remarks>
/// And a nested sequence, so one has something to reach <em>into</em>: a Select inside the
/// projection names a field two levels down, which is a field the compiler has to trace rather
/// than a chain it has to understand.
/// </remarks>
public class Team
{
    public required Person Lead { get; init; }

    public Person[] Members { get; init; } = [];
}