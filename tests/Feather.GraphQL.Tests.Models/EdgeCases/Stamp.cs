namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>A type that arrives as one value however many properties it has.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(StampConverter))]
public class Stamp
{
    public string Issuer { get; set; } = "";

    public string Serial { get; set; } = "";
}