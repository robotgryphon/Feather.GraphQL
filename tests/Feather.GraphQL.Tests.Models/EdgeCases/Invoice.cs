using Feather.GraphQL.Tests.Models.Countries;

namespace Feather.GraphQL.Tests.Models.EdgeCases;

/// <summary>
/// A queried type holding values their models take whole.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus model for the same reason <c>Listing</c> is: the
/// document tests compare the corpus byte for byte, and a member added there would change what
/// they pin.
/// </remarks>
public class Invoice
{
    public string Number { get; set; } = "";

    /// <summary>A value type whose model converts it — two fields in C#, one on the wire.</summary>
    public Money Total { get; set; }

    /// <summary>The same again as a reference type, which is the shape this was reported as.</summary>
    public Stamp Issued { get; set; } = new();

    /// <summary>A member whose converter its own type does not carry.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(PlaceConverter))]
    public Place Where { get; set; } = new();

    /// <summary>The same type with nothing said about it, which is an object like any other.</summary>
    public Place Origin { get; set; } = new();
}