namespace Feather.GraphQL.Tests.Models.Countries;

/// <summary>
/// A queried type declared the two ways a generated reader cannot fill.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus model for the same reason <c>Region</c> is: the
/// document tests compare the corpus byte for byte, and a member added there would change what
/// they pin.
/// </remarks>
public class Listing
{
    public string Name { get; set; } = "";

    /// <summary>Many of something, held as anything but the array a reader fills.</summary>
    public System.Collections.Generic.List<Country> Members { get; set; } = [];

    /// <summary>A type with no getter of the reader's and no converter of the model's.</summary>
    public TimeSpan Span { get; set; }

    /// <summary>Many of itself, so a projection has something to flatten.</summary>
    public Listing[] Related { get; set; } = [];

    /// <summary>A list of scalars, which needs no selection set of its own.</summary>
    public string[] Tags { get; set; } = [];
}