namespace Feather.GraphQL.Linq.Compiler.Tests.Base;

/// <summary>What a projection makes up client-side: a type that is not the graph's.</summary>
public class Renamed
{
    public string Title { get; set; } = "";
}

/// <summary>
/// Code of the caller's own, which a projection may call and the compiled shaping copies.
/// </summary>
/// <remarks>
/// Public because a chain is written in a test and compiled again in a snippet, and both have to
/// be able to see what it names.
/// </remarks>
public static class CallersOwn
{
    public static string Joined(this IEnumerable<string> values) => string.Join(", ", values);

    public static int Weigh(this IEnumerable<Country> countries) => countries.Count();

    public static string Describe(this Country country) => country.Name;

    /// <summary>Hands the query back untouched, which is still something the body does to it.</summary>
    public static IQueryable<T> Wrap<T>(IQueryable<T> query) => query;
}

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

/// <summary>
/// A queried type two collections deep, so a projection has something real to flatten.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus for the same reason the rest of these are: the
/// document tests compare the corpus byte for byte.
/// </remarks>
public class Hemisphere
{
    public string Name { get; set; } = "";

    public Continent[] Continents { get; set; } = [];
}

/// <summary>A queried type whose collections are read-only, which is the shape this prefers.</summary>
public class Catalogue
{
    public string Name { get; set; } = "";

    public System.Collections.Generic.IReadOnlyCollection<Country> Entries { get; set; } = [];
}

/// <summary>A queried type holding many of something nothing knows how to build.</summary>
public class Hoard
{
    public string Name { get; set; } = "";

    public Sack Tags { get; set; } = new("");
}

/// <summary>
/// Enumerable, and buildable no way this recognises: no constructor taking a collection, no
/// parameterless one to add to, and nothing saying how a collection expression would make one.
/// </summary>
public sealed class Sack(string only) : System.Collections.Generic.IEnumerable<string>
{
    private readonly string _only = only;

    public System.Collections.Generic.IEnumerator<string> GetEnumerator()
    {
        yield return _only;
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Somewhere a projection might read a value that is not the row's.</summary>
public static class Labels
{
    public static string Default { get; } = "none";

    /// <summary>A sequence of the caller's own, which a projection may filter against a row.</summary>
    public static string[] All { get; } = [];

    /// <summary>A lookup of the caller's own, which a projection may index with a row's field.</summary>
    public static System.Collections.Generic.Dictionary<string, string> Map { get; } = [];
}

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

/// <summary>A type that arrives as one value however many properties it has.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(StampConverter))]
public class Stamp
{
    public string Issuer { get; set; } = "";

    public string Serial { get; set; } = "";
}

/// <summary>The same shape with no converter on it, so it stays an object.</summary>
public class Place
{
    public string City { get; set; } = "";

    public string Country { get; set; } = "";
}

/// <summary>A queried type naming a converter nothing can build.</summary>
public class Sealed
{
    public string Label { get; set; } = "";

    public Locked Lock { get; set; } = new();
}

/// <inheritdoc cref="Sealed"/>
[System.Text.Json.Serialization.JsonConverter(typeof(LockedConverter))]
public class Locked
{
    public string Key { get; set; } = "";
}

/// <summary>Reads the whole stamp out of the one string the server sends.</summary>
public sealed class StampConverter : System.Text.Json.Serialization.JsonConverter<Stamp>
{
    public override Stamp Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
    {
        string[] parts = (reader.GetString() ?? "").Split(':');

        return new Stamp { Issuer = parts[0], Serial = parts.Length > 1 ? parts[1] : "" };
    }

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Stamp value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.Issuer + ":" + value.Serial);
}

/// <inheritdoc cref="StampConverter"/>
public sealed class PlaceConverter : System.Text.Json.Serialization.JsonConverter<Place>
{
    public override Place Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => new() { City = reader.GetString() ?? "" };

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Place value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value.City);
}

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
