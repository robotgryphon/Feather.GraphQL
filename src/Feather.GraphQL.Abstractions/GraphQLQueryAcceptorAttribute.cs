using JetBrains.Annotations;

namespace Feather.GraphQL;

/// <summary>
/// Marks the member a type's <c>[GraphQLQuery]</c> queries are sent through.
/// </summary>
/// <remarks>
/// <para>
/// The compiler writes a query's request; it does not send it, and it does not know how. This
/// says what the request is handed to, and nothing about what that is. What connects the member to
/// a transport is an extension method a provider supplies for the member's type:
/// </para>
/// <code>
/// ValueTask&lt;TResult&gt; SendGraphQLAsync&lt;TResult&gt;(
///     this TAcceptor acceptor,
///     ReadOnlyMemory&lt;byte&gt; body,
///     GraphQLReplyParser&lt;TResult&gt; parse,
///     CancellationToken cancellationToken);
/// </code>
/// <para>
/// declared in the <c>Feather.GraphQL</c> namespace. <c>Feather.GraphQL.Linq.Providers.HttpClient</c>
/// supplies one for <c>HttpClient</c>; anything else can be an acceptor by supplying its own.
/// </para>
/// <para>
/// The declaring type has to be <c>partial</c>, since the compiler adds the method that reaches
/// the member, and it may hold one acceptor. A static query needs a static acceptor. A primary
/// constructor's parameter cannot be one — another part of the type cannot see it — so assign it
/// to a field and mark the field.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// public partial class CountryQueries(HttpClient client)
/// {
///     [GraphQLQueryAcceptor]
///     private readonly HttpClient _client = client;
///
///     [GraphQLQuery]
///     private IQueryable&lt;Country&gt; ByCode(string code)
///         =&gt; GraphQLQueryable.For&lt;Country&gt;("countries").Where(c =&gt; c.Code == code);
///
///     public Task&lt;Country&gt; OneAsync(string code, CancellationToken token)
///         =&gt; ByCode(code).FirstAsync(token);
/// }
/// </code>
/// </example>
[PublicAPI]
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, Inherited = false)]
public sealed class GraphQLQueryAcceptorAttribute : Attribute;
