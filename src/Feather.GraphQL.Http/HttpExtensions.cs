using System.Reflection;
using Feather.GraphQL.Serialization;

namespace Feather.GraphQL.Http;

public static class HttpExtensions
{
    /// <summary>
    /// The request headers, rendered once.
    /// </summary>
    /// <remarks>
    /// Every one of these was rebuilt per request: three media types and a charset parsed from
    /// their strings, and a user agent that read the assembly's name twice — <see
    /// cref="Assembly.GetName()"/> builds a fresh <see cref="AssemblyName"/> each call — to
    /// format a value that cannot change while the process is running. Together that was around
    /// 700 ns and 2.4 KB per request, which on a small reply was more than the rest of the
    /// client's work put together.
    /// </remarks>
    private static readonly string ACCEPT = string.Join(", ", GraphQLHttpConstants.RESPONSE_CONTENT_TYPES);

    private static readonly string USER_AGENT = UserAgent();

    private const string JSON_CONTENT_TYPE = "application/json";

    private static string UserAgent()
    {
        var assembly = typeof(HttpExtensions).Assembly.GetName();

        return $"{assembly.Name}/{assembly.Version}";
    }

    extension(HttpRequestMessage message)
    {
        /// <summary>
        /// Adds the headers every GraphQL request carries.
        /// </summary>
        /// <remarks>
        /// Added unparsed. The values are constants this assembly wrote itself, so there is
        /// nothing for the header parser to find — and a parsed value is an object the whole
        /// process would then share, which a caller reaching into <c>Headers.Accept</c> could
        /// mutate out from under every later request.
        /// </remarks>
        private void AddGraphQLRequestHeaders()
        {
            message.Headers.TryAddWithoutValidation("Accept", ACCEPT);
            message.Headers.TryAddWithoutValidation("Accept-Charset", "utf-8");
            message.Headers.TryAddWithoutValidation("User-Agent", USER_AGENT);
        }
    }

    extension(HttpClient client)
    {
        /// <summary>
        /// Posts a body that is already the bytes to send.
        /// </summary>
        /// <remarks>
        /// <para>
        /// The entry point a compiled query uses. Its body was assembled from constants the
        /// compiler printed and the values the caller passed, so there is nothing left for this to
        /// serialize — the bytes go to the transport as they are, without being copied into an
        /// array first.
        /// </para>
        /// <para>
        /// The body must outlive the send, which it does: the request is awaited here, and a
        /// caller disposes the body afterwards. Returning its buffer to the pool before this
        /// returns would hand the same memory to someone else while it was still being read.
        /// </para>
        /// </remarks>
        /// <param name="body">The request body, as UTF-8 JSON.</param>
        /// <param name="endpoint">
        /// Where to post. A relative URI is resolved against the client's
        /// <see cref="HttpClient.BaseAddress"/> by <see cref="HttpClient"/> itself; null posts to
        /// the base address as-is.
        /// </param>
        /// <param name="cancellationToken">Cancels the request.</param>
        public async ValueTask<HttpResponseMessage> PostGraphQLBodyAsync(
                ReadOnlyMemory<byte> body,
                Uri? endpoint = null,
                CancellationToken cancellationToken = default)
        {
            if (body.IsEmpty)
                throw new ArgumentException("A request body cannot be empty.", nameof(body));

            cancellationToken.ThrowIfCancellationRequested();

            var content = new ReadOnlyMemoryContent(body);

            content.Headers.TryAddWithoutValidation("Content-Type", JSON_CONTENT_TYPE);

            var message = new HttpRequestMessage
            {
                Method = HttpMethod.Post,
                Content = content,
                RequestUri = endpoint ?? client.BaseAddress
            };

            message.AddGraphQLRequestHeaders();

            // Headers only, for the reason the translated path gives: the reply is buffered into
            // pooled memory by whoever reads it, and letting HttpClient buffer it first would mean
            // holding the same bytes twice.
            return await client
                    .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                    .ConfigureAwait(false);
        }
    }

    extension(HttpResponseMessage response)
    {
        /// <summary>
        /// Reads the reply with a parser written for this query's own reply.
        /// </summary>
        /// <remarks>
        /// The preferred path for a compiled query, and the reason this package no longer owns
        /// reading: the parser is generated from the selection set, so the rows arrive in the shape
        /// the caller asked for, in one pass, with no contract resolved and nothing materialized on
        /// the way that is not the answer. What this adds is the part that is the transport's — the
        /// pooled buffer, and what a failed reply means.
        /// </remarks>
        /// <typeparam name="TResult">What the parser produces.</typeparam>
        /// <param name="parse">The generated parser.</param>
        /// <param name="cancellationToken">Cancels the read.</param>
        /// <exception cref="GraphQLHttpException">
        /// The reply carried an <c>errors</c> array, or carried no <c>data</c> at all.
        /// </exception>
        public async ValueTask<TResult> ReadGraphQLReplyAsync<TResult>(
                GraphQLReplyParser<TResult> parse,
                CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(response);
            ArgumentNullException.ThrowIfNull(parse);

            using var body = await ResponseBuffer
                    .ReadAsync(response.Content, cancellationToken)
                    .ConfigureAwait(false);

            var result = parse(body.Bytes.Span, out bool hasData, out bool hasErrors);

            // The errors themselves are not collected on the way past — a reply that carries them
            // is the failing one, and rescanning it costs nothing a successful read pays.
            Ensure(response, hasErrors, hasData, errors: null, body.Bytes);

            return result;
        }

    }

    /// <summary>
    /// Throws what a failed reply means, for the readers that share one idea of failure.
    /// </summary>
    /// <remarks>
    /// Errors first, before the status code: a GraphQL server answers a failed query with 200 and
    /// an <c>errors</c> array far more often than with a failing status, and the array says more
    /// than the status would. A reply with neither errors nor <c>data</c> is still a failure —
    /// there is nothing to return and no explanation of why.
    /// </remarks>
    private static void Ensure(
        HttpResponseMessage response,
        bool hasErrors,
        bool hasData,
        Primitives.GraphQLError[]? errors,
        ReadOnlyMemory<byte> body)
    {
        if (hasErrors)
            throw new GraphQLHttpException(errors ?? GraphQLResponseReader.ErrorsIn(body) ?? [], response);

        response.EnsureSuccessStatusCode();

        if (!hasData)
            throw new GraphQLHttpException(errors: null, response);
    }
}
