namespace Feather.GraphQL.Linq.Compiler.Tests.Base;

/// <summary>
/// A type carrying the shapes a reply model has to handle beyond flat strings.
/// </summary>
/// <remarks>
/// Declared here rather than added to the corpus model, which every document test compares
/// against byte for byte: a field added there would change documents those tests pin.
/// </remarks>
public class Region
{
    public string Name { get; set; } = "";

    public int Population { get; set; }

    public double? Area { get; set; }

    public bool Coastal { get; set; }

    public Country[] Countries { get; set; } = [];

    /// <summary>A list of scalars, which is a leaf on the wire but still an array.</summary>
    public string[] Tags { get; set; } = [];

    /// <summary>Many of something, held the way most models hold many of something.</summary>
    public System.Collections.Generic.List<Country> Sites { get; set; } = [];

    /// <summary>Many of something the caller says nothing may be added to.</summary>
    public System.Collections.Generic.IReadOnlyCollection<Country> Neighbours { get; set; } = [];

    /// <summary>Many of something only a collection expression builds.</summary>
    public System.Collections.Immutable.ImmutableArray<Country> Borders { get; set; }

    /// <summary>Many of something with a constructor that takes them.</summary>
    public Ledger Ledger { get; set; } = new([]);

    /// <summary>A member whose model says how it is written, and so how it is read.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(EpochConverter))]
    public DateTime Founded { get; set; }

    /// <summary>The same date with nothing said about it: the serializer's own format.</summary>
    public DateTime Founded2 { get; set; }

    public Guid Id { get; set; }

    /// <summary>A type that carries its own converter, rather than a member that does.</summary>
    public Money Money { get; set; }

    /// <summary>An enum by name, which takes a factory to read.</summary>
    [System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
    public Climate Climate { get; set; }
}

/// <summary>
/// A collection of the caller's own, built the way most of them are: by handing it the values.
/// </summary>
public sealed class Ledger(System.Collections.Generic.IEnumerable<string> entries)
    : System.Collections.Generic.IEnumerable<string>
{
    private readonly System.Collections.Generic.List<string> _entries = [.. entries];

    public System.Collections.Generic.IEnumerator<string> GetEnumerator() => _entries.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

/// <summary>Whatever this means on the wire, the model is the one that says so.</summary>
[System.Text.Json.Serialization.JsonConverter(typeof(MoneyConverter))]
public readonly record struct Money(decimal Amount);

public enum Climate { Temperate, Tropical, Arid }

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

/// <inheritdoc cref="EpochConverter"/>
public sealed class MoneyConverter : System.Text.Json.Serialization.JsonConverter<Money>
{
    public override Money Read(
        ref System.Text.Json.Utf8JsonReader reader,
        Type typeToConvert,
        System.Text.Json.JsonSerializerOptions options)
        => new(reader.GetDecimal());

    public override void Write(
        System.Text.Json.Utf8JsonWriter writer,
        Money value,
        System.Text.Json.JsonSerializerOptions options)
        => writer.WriteNumberValue(value.Amount);
}
