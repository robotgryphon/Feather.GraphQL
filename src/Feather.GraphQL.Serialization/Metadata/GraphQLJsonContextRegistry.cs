using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using JetBrains.Annotations;

namespace Feather.GraphQL.Metadata;

/// <summary>
/// The <see cref="JsonSerializerOptions"/> a model's own <see cref="JsonConverter"/>s are called
/// with, and what those converters can resolve through them.
/// </summary>
/// <remarks>
/// <para>
/// Replies are read by readers the compiler generates, field by field, with no serializer
/// contract. The one place System.Text.Json is still in the path is a member whose type or
/// declaration names a <c>[JsonConverter]</c>: the generated reader hands that member to the
/// converter, and a converter is called with options. These are those options — camel case, and
/// whatever has been registered here.
/// </para>
/// <para>
/// Nothing registers here automatically any more. A converter that only reads tokens needs nothing;
/// one that deserializes a nested value through the options needs that value's contract, and the
/// context that has it is registered with <see cref="Register(IJsonTypeInfoResolver)"/> — once, at
/// startup. There is no reflection fallback: a type no registered context covers is a failure at
/// the point it is read, rather than something that works until it is published.
/// </para>
/// </remarks>
[PublicAPI]
public static class GraphQLJsonContextRegistry
{
    private static readonly List<IJsonTypeInfoResolver> _resolvers = [];
    private static readonly List<JsonConverter> _converters = [];
    private static readonly Lock _gate = new();
    private static JsonSerializerOptions? _options;


    /// <summary>
    /// Adds a converter to the ones replies are read with.
    /// </summary>
    /// <remarks>
    /// For a converter another converter defers to through the options, which it can only find if
    /// the options carry it.
    /// </remarks>
    public static void Register(JsonConverter converter)
    {
        ArgumentNullException.ThrowIfNull(converter);

        lock (_gate)
        {
            _converters.Add(converter);
            _options = null;
        }
    }

    /// <summary>Adds a context's contracts to the ones a converter can resolve through the options.</summary>
    public static void Register(IJsonTypeInfoResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        lock (_gate)
        {
            _resolvers.Add(resolver);

            // Options are immutable once used, so a late registration gets a fresh set rather
            // than being silently ignored.
            Volatile.Write(ref _options, null);
        }
    }

    /// <summary>The options results are read with. Public so a test can ask where a contract came from.</summary>
    /// <remarks>
    /// Read without taking the lock once there is something to read. This sits on the per-query
    /// path, and a lock there would be paid by every request to guard a field that is written
    /// once at startup in every program that is not still registering contexts.
    /// </remarks>
    public static JsonSerializerOptions Options
    {
        get
        {
            var current = Volatile.Read(ref _options);

            if (current is not null)
                return current;

            lock (_gate)
            {
                current = _options ??= Build();
                Volatile.Write(ref _options, current);

                return current;
            }
        }
    }

    /// <summary>
    /// The contract for one type — generated when a registered context covers it, reflected when
    /// none does.
    /// </summary>
    public static JsonTypeInfo TypeInfo(Type type) => Options.GetTypeInfo(type);


    private static JsonSerializerOptions Build()
    {
        // Registered contexts and nothing else. A reflection resolver used to sit at the end of
        // this chain so that a type no context covered still materialized — which is exactly what
        // an AOT build cannot do, and it made every read through this registry unanalyzable. A
        // type nobody declared is now a clear failure at the point of reading rather than a
        // silent dependence on reflection that only fails once published.
        var chain = new List<IJsonTypeInfoResolver>(_resolvers);

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            TypeInfoResolver = JsonTypeInfoResolver.Combine([.. chain]).WithAddedModifier(NothingIsRequired)
        };

        foreach (var converter in _converters)
            options.Converters.Add(converter);

        return options;
    }

    /// <summary>
    /// A projection asks for a subset of the type's fields, so the response legitimately omits
    /// the rest — including members marked <c>required</c>, which the serializer would otherwise
    /// refuse to leave unset. Requiredness is the server's contract to enforce, not the
    /// materializer's, and enforcing it here would make <c>Select(p =&gt; p.Name)</c> fail on any
    /// type with a required member.
    /// </summary>
    /// <remarks>
    /// Applied over the whole chain, so it holds for generated contracts as well as reflected
    /// ones — a modifier changes the contract model, not how it was built.
    /// </remarks>
    private static void NothingIsRequired(JsonTypeInfo info)
    {
        if (info.Kind is not JsonTypeInfoKind.Object)
            return;

        foreach (var property in info.Properties)
            property.IsRequired = false;
    }
}
