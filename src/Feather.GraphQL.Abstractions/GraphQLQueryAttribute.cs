using JetBrains.Annotations;

namespace Feather.GraphQL;

/// <summary>
/// Declares a LINQ chain the compiler writes out as the request it stands for.
/// </summary>
/// <remarks>
/// <para>
/// The method's body is the chain, rooted at <c>GraphQLQueryable.For</c>; it returns the
/// queryable, and its parameters are the only values the chain may read. The terminal is written
/// where the method is called, applied directly to the call, and the compiler replaces the pair
/// with the request — the document, the variables and a reader for the reply, all written out at
/// build time. Nothing is composed at run time, so no expression tree is built and nothing is read
/// back out of one.
/// </para>
/// <example>
/// <code>
/// public partial class CountryQueries(HttpClient client)
/// {
///     // Where every query in the type is sent. See GraphQLQueryAcceptorAttribute.
///     [GraphQLQueryAcceptor]
///     private readonly HttpClient _client = client;
///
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
/// Nothing may sit between the call and its terminal — <c>ByCode(code).Take(5).FirstAsync()</c>
/// is <c>FGQL018</c> — since an operator there is one the document was printed without. What the
/// caller does with the answer once it is awaited is the caller's own code, and runs as written.
/// </para>
/// <para>
/// A chain the compiler cannot compile is <c>FGQL015</c>, an error: nothing runs a query at run
/// time that was not compiled. The query is sent through the type's
/// <see cref="GraphQLQueryAcceptorAttribute">acceptor</see>, and runs under NativeAOT without
/// qualification.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Method)]
[PublicAPI]
public sealed class GraphQLQueryAttribute : Attribute;
