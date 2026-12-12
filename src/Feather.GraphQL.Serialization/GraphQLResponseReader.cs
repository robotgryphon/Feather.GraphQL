using System.Text.Json;
using Feather.GraphQL.Primitives;

namespace Feather.GraphQL.Serialization;

/// <summary>
/// Reads a reply out of the bytes a server sent.
/// </summary>
internal static class GraphQLResponseReader
{
    /// <summary>
    /// Reads a reply's <c>errors</c> and nothing else.
    /// </summary>
    /// <remarks>
    /// For a caller that has already read the reply some other way and needs the errors it was
    /// told were there — a transport handed a generated reader, which gets back a flag rather
    /// than the errors themselves.
    /// </remarks>
    public static GraphQLError[]? ErrorsIn(ReadOnlyMemory<byte> body) => body.Length == 0 ? null : Errors(body);

    /// <summary>
    /// Rescans a reply for its <c>errors</c>, ignoring everything else in it.
    /// </summary>
    /// <remarks>
    /// A second pass, and deliberately so: it runs only on a reply that was already going to
    /// fail. Buying this guarantee with a pass over every successful reply — scanning the
    /// envelope first and reading the payload after — is what this reader exists to avoid, and
    /// costs more than the payload-shaped reads it protects.
    /// </remarks>
    private static GraphQLError[]? Errors(ReadOnlyMemory<byte> body)
    {
        try
        {
            var reader = new Utf8JsonReader(body.Span);

            if (!reader.Read() || reader.TokenType is not JsonTokenType.StartObject)
                return null;

            while (reader.Read() && reader.TokenType is JsonTokenType.PropertyName)
            {
                bool isErrors = reader.ValueTextEquals("errors"u8);

                reader.Read();

                if (!isErrors)
                {
                    reader.Skip();
                    continue;
                }

                return JsonSerializer.Deserialize(ref reader, GraphQLErrorContext.Default.GraphQLErrorArray);
            }
        }
        catch (JsonException)
        {
            // The body is malformed past the point the payload failed at. The caller's own
            // exception describes that, and is the one worth raising.
        }

        return null;
    }
}
