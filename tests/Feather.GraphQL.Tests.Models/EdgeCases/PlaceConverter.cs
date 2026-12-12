namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <inheritdoc cref="StampConverter"/>
public sealed class PlaceConverter : System.Text.Json.Serialization.JsonConverter<Place>
{
    public override Place Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => new() { City = reader.GetString() ?? "" };

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Place value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.City);
}