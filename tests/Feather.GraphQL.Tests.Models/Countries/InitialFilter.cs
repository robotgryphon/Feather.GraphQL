namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>
/// A filter over a value whose schema name cannot be guessed.
/// </summary>
/// <remarks>
/// <c>char</c> is a schema's choice between a one-character <c>String</c> and a number, and
/// the compiler's <c>GraphQLTypeFacts.ScalarName</c> declines to make it.
/// A filter over one therefore stays in a variable of the filter input's own type, where nothing
/// has to name the value at all.
/// </remarks>
public class InitialFilter
{
    public char Initial { get; set; }
}