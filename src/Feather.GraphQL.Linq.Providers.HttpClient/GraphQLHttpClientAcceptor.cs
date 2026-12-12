using System.ComponentModel;
using Feather.GraphQL.Http;
using Feather.GraphQL.Serialization;
using JetBrains.Annotations;

// The namespace every acceptor's transport is declared in, because it is the one the generated
// code imports: it cannot import the namespace of a provider it does not know exists.
// ReSharper disable once CheckNamespace
namespace Feather.GraphQL;

/// <summary>
/// Makes an <see cref="HttpClient"/> something a <see cref="GraphQLQueryAcceptorAttribute"/> can
/// mark.
/// </summary>
/// <remarks>
/// <para>
/// The whole of what joins a compiled query to HTTP. The compiler writes the request and the
/// reader and hands both to whatever the type's acceptor is; this is what happens next when that
/// is a client. It posts to the client's <see cref="HttpClient.BaseAddress"/>, with whatever
/// headers, auth and retry the client was configured with.
/// </para>
/// <para>
/// A classic extension method rather than an extension block, because the compiler looks for it
/// by name and receiver to say, at the acceptor, when nothing connects it — and that is the shape
/// it can find in any assembly.
/// </para>
/// </remarks>
[PublicAPI]
public static class GraphQLHttpClientAcceptor
{
    /// <summary>
    /// Posts a compiled query's body and reads the reply with its generated reader.
    /// </summary>
    /// <remarks>
    /// Called by generated code, which is why it is hidden: a request body written by hand goes
    /// through <see cref="HttpExtensions"/> instead.
    /// </remarks>
    /// <exception cref="GraphQLHttpException">
    /// The server answered with GraphQL <c>errors</c> — whatever its status — or with a success
    /// status and no <c>data</c>.
    /// </exception>
    /// <exception cref="HttpRequestException">
    /// The server answered with a failing status and no GraphQL errors to say why.
    /// </exception>
    [EditorBrowsable(EditorBrowsableState.Never)]
    public static async ValueTask<TResult> SendGraphQLAsync<TResult>(
        this HttpClient client,
        ReadOnlyMemory<byte> body,
        GraphQLReplyParser<TResult> parse,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(parse);

        using var response = await client
            .PostGraphQLBodyAsync(body, null, cancellationToken)
            .ConfigureAwait(false);

        return await response
            .ReadGraphQLReplyAsync(parse, cancellationToken)
            .ConfigureAwait(false);
    }
}
