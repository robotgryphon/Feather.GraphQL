namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>Reads the whole stamp out of the one string the server sends.</summary>
public sealed class StampConverter : System.Text.Json.Serialization.JsonConverter<Stamp>
{
    public override Stamp Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
    {
        string[] parts = (reader.GetString() ?? "").Split(':');

        return new Stamp { Issuer = parts[0], Serial = parts.Length > 1 ? parts[1] : "" };
    }

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Stamp value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.Issuer + ":" + value.Serial);
}