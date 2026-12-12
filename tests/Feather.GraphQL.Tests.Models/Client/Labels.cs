namespace Feather.GraphQL.Tests.Models.Client;

/// <summary>Somewhere a projection might read a value that is not the row's.</summary>
public static class Labels
{
    public static string Default { get; } = "none";

    /// <summary>A sequence of the caller's own, which a projection may filter against a row.</summary>
    public static string[] All { get; } = [];

    /// <summary>A lookup of the caller's own, which a projection may index with a row's field.</summary>
    public static System.Collections.Generic.Dictionary<string, string> Map { get; } = [];
}