namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>
/// Enumerable, and buildable no way this recognises: no constructor taking a collection, no
/// parameterless one to add to, and nothing saying how a collection expression would make one.
/// </summary>
public sealed class Sack(string only) : System.Collections.Generic.IEnumerable<string>
{
    private readonly string _only = only;

    public System.Collections.Generic.IEnumerator<string> GetEnumerator()
    {
        yield return _only;
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}