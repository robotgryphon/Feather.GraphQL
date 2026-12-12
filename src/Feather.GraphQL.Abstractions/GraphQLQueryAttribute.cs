using System.Diagnostics.CodeAnalysis;
using JetBrains.Annotations;

namespace Feather.GraphQL;

/// <summary>
/// Declares a query the compiler writes the implementation for.
/// </summary>
/// <remarks>
/// <para>
/// The shape <c>[GeneratedRegex]</c> and <c>[LoggerMessage]</c> use: the method stands in for the
/// work, and the compiler supplies what it does. What makes it worth having here is where the
/// values come from — they are the method's own parameters, handed over by the caller. Nothing is
/// composed, so no expression tree is built, nothing is walked, and nothing is read back out of a
/// closure.
/// </para>
/// <para>
/// There are two ways to say what the query is, and the method says which by its own shape:
/// </para>
/// <example>
/// <code>
/// public partial class CountryQueries(HttpClient client)
/// {
///     // Where every query in the type is sent. See GraphQLQueryAcceptorAttribute.
///     [GraphQLQueryAcceptor]
///     private readonly HttpClient _client = client;
///
///     // A document, on a partial method: the compiler writes the body.
///     [GraphQLQuery("query($code: String!) { countries(where: { code: { eq: $code } }) { name } }")]
///     public partial Task&lt;Country[]&gt; ByCodeAsync(string code, CancellationToken cancellationToken = default);
///
///     // A chain, as the body of a method returning the queryable: the compiler replaces every
///     // terminal applied to a call of it with the request the chain stands for.
///     [GraphQLQuery]
///     private IQueryable&lt;Country&gt; ByCode(string code)
///         =&gt; GraphQLQueryable.For&lt;Country&gt;("countries").Where(c =&gt; c.Code == code);
///
///     public Task&lt;Country&gt; OneAsync(string code, CancellationToken cancellationToken)
///         =&gt; ByCode(code).FirstAsync(cancellationToken);
/// }
/// </code>
/// </example>
/// <para>
/// They compile to the same thing. A document is read as written; a chain is translated at build
/// time into the document it stands for — and either way the request, the variables payload and
/// the reader are all written out, so the query runs without composing anything, without
/// resolving a serializer contract, and without reflecting over the type it answers with.
/// </para>
/// <para>
/// Which to write is a question of what the query is. A document says exactly what goes over the
/// wire, which is what you want when the server's schema is the thing you are working against. A
/// chain keeps the query in C# — refactored with the type it queries, checked by the compiler
/// against it — which is what you want the rest of the time.
/// </para>
/// <para>
/// A chain's method takes the values the chain reads as its parameters and returns the queryable,
/// with no terminal: the terminal is written where the method is called, applied directly to the
/// call. Nothing may sit between the two — <c>ByCode(code).Take(5).FirstAsync()</c> is
/// <c>FGQL018</c> — since an operator there is one the document was printed without. What the
/// caller does with the answer once it is awaited is the caller's own code, and runs as written.
/// </para>
/// <para>
/// Neither kind of query knows how it is sent. Both are handed to the type's
/// <see cref="GraphQLQueryAcceptorAttribute">acceptor</see>, and a provider supplies the transport
/// for the acceptor's type.
/// </para>
/// <para>
/// Both run under NativeAOT without qualification: there is no <c>Expression.Compile</c>, no
/// <c>MakeGenericType</c>, and nothing reflected. The document is a literal, the variables are
/// written by generated code, and the reply is read by a reader generated from the query's own
/// shape.
/// </para>
/// <para>
/// A chain the compiler cannot compile is <c>FGQL015</c>, and a document it cannot read is
/// <c>FGQL016</c>. Both are errors: nothing runs a query at run time that was not compiled.
/// </para>
/// </remarks>
/// <param name="document">
/// The operation to send, for a query written as a document. Every variable it declares must have
/// a parameter of the same name on the method; the one other parameter it may take is a
/// <see cref="System.Threading.CancellationToken"/>.
/// </param>
[AttributeUsage(AttributeTargets.Method)]
[PublicAPI]
public sealed class GraphQLQueryAttribute([StringSyntax("GraphQL")] string? document = null) : Attribute
{
    /// <summary>
    /// The operation to send, or null when the method's body is the query.
    /// </summary>
    /// <remarks>
    /// Which of the two it is decides how the method is implemented, and the compiler reads that
    /// from here rather than from a second attribute: a query is one idea, and telling it in
    /// GraphQL or in LINQ is not two.
    /// </remarks>
    public string? Document { get; } = document;
}
