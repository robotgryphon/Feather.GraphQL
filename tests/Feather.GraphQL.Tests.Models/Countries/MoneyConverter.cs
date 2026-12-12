namespace Feather.GraphQL.Tests.Models.Countries;

/// <inheritdoc cref="EpochConverter"/>
public sealed class MoneyConverter : System.Text.Json.Serialization.JsonConverter<Money>
{
    public override Money Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => new(reader.GetDecimal());

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Money value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteNumberValue(value.Amount);
}