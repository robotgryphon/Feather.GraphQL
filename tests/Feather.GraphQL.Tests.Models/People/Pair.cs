namespace Feather.GraphQL.Tests.Models.People;

/// <summary>A target with no settable members at all, built by its constructor.</summary>
public sealed record Pair(string Name, int Age);