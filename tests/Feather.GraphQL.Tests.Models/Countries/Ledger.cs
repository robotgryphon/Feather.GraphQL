namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>
/// A collection of the caller's own, built the way most of them are: by handing it the values.
/// </summary>
public sealed class Ledger(System.Collections.Generic.IEnumerable<string> entries)
    : System.Collections.Generic.IEnumerable<string>
{
    private readonly System.Collections.Generic.List<string> _entries = [.. entries];

    public System.Collections.Generic.IEnumerator<string> GetEnumerator() => _entries.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}