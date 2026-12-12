namespace Feather.GraphQL.Tests.Models.People;

/// <summary>
/// A model of the server's filter input, whose shape is not the element's.
/// </summary>
/// <remarks>
/// <c>Person.Home</c> is an object with a city; the filter input takes the city directly. That
/// mismatch is what the filter-shape overloads exist for.
/// </remarks>
public class PersonFilter
{
    public string? City { get; set; }
}