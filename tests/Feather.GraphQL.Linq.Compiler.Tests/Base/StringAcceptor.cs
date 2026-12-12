using System.Text;
using Feather.GraphQL.Linq.Compiler.Tests.Base;
using Feather.GraphQL.Serialization;

namespace Feather.GraphQL.Linq.Compiler.Tests.Base
{
    /// <summary>
    /// A destination for compiled queries that keeps what it was sent and answers from a string.
    /// </summary>
    /// <remarks>
    /// What these tests send queries through, so that what the generators write can be run with
    /// nothing between it and the test. It is an acceptor in the same way a client is: a type a
    /// provider — <see cref="StringAcceptorTransport"/>, here — declares <c>SendGraphQLAsync</c>
    /// for. That nothing else is needed is the point the tests rest on.
    /// </remarks>
    public sealed class StringAcceptor
    {
        /// <summary>The reply every query sent here gets.</summary>
        public string Reply { get; set; } = """{"data":null}""";

        /// <summary>The last request body sent here, as text, or null when nothing was.</summary>
        public string? Sent { get; private set; }

        /// <summary>
        /// Keeps the body, then reads the reply the way a transport does: errors and a missing
        /// <c>data</c> are failures, and the reader's answer is otherwise the result.
        /// </summary>
        internal TResult Accept<TResult>(ReadOnlyMemory<byte> body, GraphQLReplyParser<TResult> parse)
        {
            Sent = Encoding.UTF8.GetString(body.Span);

            var result = parse(Encoding.UTF8.GetBytes(Reply), out bool hasData, out bool hasErrors);

            if (hasErrors)
                throw new InvalidOperationException("The reply carried errors.");

            if (!hasData)
                throw new InvalidOperationException("The reply carried no data.");

            return result;
        }
    }
}

// The namespace generated code imports to find an acceptor's transport.
namespace Feather.GraphQL
{
    /// <summary>The provider that connects a <see cref="StringAcceptor"/> to compiled queries.</summary>
    public static class StringAcceptorTransport
    {
        public static ValueTask<TResult> SendGraphQLAsync<TResult>(
            this StringAcceptor acceptor,
            ReadOnlyMemory<byte> body,
            GraphQLReplyParser<TResult> parse,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return ValueTask.FromResult(acceptor.Accept(body, parse));
        }
    }
}
