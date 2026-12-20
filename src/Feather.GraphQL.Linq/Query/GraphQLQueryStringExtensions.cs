using JetBrains.Annotations;

namespace Feather.GraphQL.Linq.Query;

/// <summary>
/// The terminal that hands back a compiled query's document instead of sending it.
/// </summary>
/// <remarks>
/// <para>
/// Applied to a call of a <c>[GraphQLQuery]</c> method like any other terminal —
/// <c>InContinent(code).ToGraphQLQuery()</c> — and replaced the same way, by a constant: the
/// document <c>ToArrayAsync</c> would have posted, printed when you built. Nothing is sent, so the
/// declaring type needs no <c>[GraphQLQueryAcceptor]</c> for it.
/// </para>
/// <para>
/// A value the method is handed is not written into the document: it is a variable there, named
/// after its parameter and declared at the top, exactly as on the wire. The values are the
/// caller's to supply alongside, under those names.
/// </para>
/// </remarks>
[PublicAPI]
public static class GraphQLQueryStringExtensions
{
    extension<T>(IQueryable<T> source)
    {
        /// <summary>The GraphQL document this query sends, as the compiler printed it.</summary>
        public string ToGraphQLQuery()
        {
            ArgumentNullException.ThrowIfNull(source);

            // The compiler replaces the call with the document; reaching this means it did not.
            throw GraphQLTranslationException.NotCompiled();
        }
    }
}
