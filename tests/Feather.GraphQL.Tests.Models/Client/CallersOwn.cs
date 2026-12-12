using Feather.GraphQL.Tests.Models.Countries;

namespace Feather.GraphQL.Tests.Models.Client;

/// <summary>
/// Code of the caller's own, which a projection may call and the compiled shaping copies.
/// </summary>
/// <remarks>
/// Public because a chain is written in a test and compiled again in a snippet, and both have to
/// be able to see what it names.
/// </remarks>
public static class CallersOwn
{
    public static string Joined(this IEnumerable<string> values) => string.Join(", ", values);

    public static int Weigh(this IEnumerable<Country> countries) => countries.Count();

    public static string Describe(this Country country) => country.Name;

    /// <summary>Hands the query back untouched, which is still something the body does to it.</summary>
    public static IQueryable<T> Wrap<T>(IQueryable<T> query) => query;
}