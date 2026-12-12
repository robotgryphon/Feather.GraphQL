namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>Whatever this means on the wire, the model is the one that says so.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(MoneyConverter))]
public readonly record struct Money(decimal Amount);