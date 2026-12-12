namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <inheritdoc cref="Sealed"/>
[System.Text.Json.Serialization.JsonConverter(typeof(LockedConverter))]
public class Locked
{
    public string Key { get; set; } = "";
}