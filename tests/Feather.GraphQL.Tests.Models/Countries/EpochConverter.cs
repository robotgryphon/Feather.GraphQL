namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>A converter of the model's own, which a generated reader has to read through.</summary>
public sealed class EpochConverter : System.Text.Json.Serialization.JsonConverter<DateTime>
{
    public override DateTime Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => DateTime.UnixEpoch.AddSeconds(reader.GetInt64());

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        DateTime value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteNumberValue((long)(value - DateTime.UnixEpoch).TotalSeconds);
}