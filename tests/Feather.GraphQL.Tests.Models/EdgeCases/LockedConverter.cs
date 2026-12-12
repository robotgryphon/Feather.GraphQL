namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>A converter with no constructor taking nothing, which nothing can ask for.</summary>
public sealed class LockedConverter(string salt) : System.Text.Json.Serialization.JsonConverter<Locked>
{
    private readonly string _salt = salt;

    public override Locked Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => new() { Key = _salt + reader.GetString() };

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Locked value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.Key);
}