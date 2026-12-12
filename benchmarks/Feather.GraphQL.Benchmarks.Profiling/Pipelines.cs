using System.Buffers;
using System.Text.Json;
using Feather.GraphQL.Benchmarks;
using Feather.GraphQL.Http;
using Feather.GraphQL.Serialization;
using Feather.GraphQL.Linq.Filtering;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Benchmarks.Profiling;

/// <summary>
/// One call each, for the pipelines worth profiling.
/// </summary>
/// <remarks>
/// <para>
/// Each is the whole of what a caller does: post, and read what comes back. They ask for the same
/// fields and are answered with the same bytes, so a profile of one is comparable with a profile
/// of the other — which is the only reason to have them in one program.
/// </para>
/// <para>
/// The methods are deliberately shallow. A profiler attributes to frames, and a wrapper of this
/// library's between the caller and the work would be a frame in every profile that says nothing
/// about either pipeline.
/// </para>
/// </remarks>
internal static partial class Pipelines
{
    /// <summary>What the compiled pipelines are sent through.</summary>
    /// <remarks>
    /// Static, because the compiled queries are. <see cref="Program"/> assigns it the same client
    /// it hands the other pipelines, before any of them runs.
    /// </remarks>
    [GraphQLQueryAcceptor]
    public static HttpClient Client { get; set; } = null!;

    private const string ContinentCode = "EU";

    /// <summary>The variables the filtered document binds.</summary>
    /// <remarks>
    /// Built once. A caller sending the same query repeatedly holds theirs the same way,
    /// and rebuilding it per iteration would measure the dictionary rather than the request.
    /// </remarks>
    private static readonly Dictionary<string, object?> _continent =
        new() { ["continent"] = ContinentCode };

    /// <summary>The document, written out, as a caller with no LINQ would send it.</summary>
    private const string Query =
        "query { countries { name continent { name } } }";

    /// <inheritdoc cref="Query"/>
    private const string FilteredQuery =
        "query($continent: String!) { countries(filter: { continent: { eq: $continent } }) "
        + "{ name continent { name } } }";

    /// <summary>
    /// Post a document and read the reply into a declared type.
    /// </summary>
    /// <remarks>
    /// Nothing is generated for this: the reply goes through <c>System.Text.Json</c> and the
    /// caller's own declared contract. What a profile should show is where that costs more than a
    /// reader written for one query's shape.
    /// </remarks>
    public static async Task<int> StaticAsync(HttpClient client)
    {
        using var response = await client.SendGraphQLQueryAsync(Query).ConfigureAwait(false);

        return (await response.ReadGraphQLAsync<CountriesData>().ConfigureAwait(false)).Countries.Length;
    }

    /// <summary>The same document with a variable, whose body the caller has to build.</summary>
    /// <remarks>
    /// <para>
    /// The row under investigation. It allocates about three times what the unfiltered one does
    /// for a reply of the same size, and the difference is all on the sending side — this builds
    /// an envelope per request through a serializer, where the unfiltered path sends a constant.
    /// </para>
    /// <para>
    /// Kept byte-for-byte what <c>ClientComparison.StaticFiltered</c> does, so a profile of this
    /// is a profile of that.
    /// </para>
    /// </remarks>
    public static async Task<int> StaticFilteredAsync(HttpClient client)
    {
        using var response = await client
            .SendGraphQLQueryAsync(FilteredQuery, _continent)
            .ConfigureAwait(false);

        return (await response.ReadGraphQLAsync<CountriesData>().ConfigureAwait(false)).Countries.Length;
    }

    /// <summary>
    /// The same query as a compiled chain.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The document was printed at build time, the payload is written from the method's own
    /// parameters, and the reply is read by a reader generated for this query's shape. The body
    /// below never runs — every call to it is replaced by what it compiles to — so a frame for it
    /// in a profile would mean the interception did not happen.
    /// </para>
    /// <para>
    /// The request goes through <see cref="Client"/>, not the parameter, which is taken only so
    /// every phase has the same shape and the loop can call each through one delegate type.
    /// </para>
    /// </remarks>
    public static async Task<int> CompiledAsync(HttpClient client)
        => (await Compiled().ToArrayAsync(CancellationToken.None).ConfigureAwait(false)).Length;

    /// <inheritdoc cref="CompiledAsync"/>
    public static async Task<int> CompiledFilteredAsync(HttpClient client)
        => (await CompiledFiltered(ContinentCode).ToArrayAsync(CancellationToken.None).ConfigureAwait(false)).Length;

    [GraphQLQuery]
    private static IQueryable<Country> Compiled()
        => GraphQLQueryable.For<Country>("countries")
            .Select(c => new Country { Name = c.Name, Continent = new Continent { Name = c.Continent.Name } });

    /// <inheritdoc cref="Compiled"/>
    [GraphQLQuery]
    private static IQueryable<Country> CompiledFiltered(string code)
        => GraphQLQueryable.For<Country>("countries")
            .Where("filter", (CountryFilter c) => c.Continent == code)
            .Select(c => new Country { Name = c.Name, Continent = new Continent { Name = c.Continent.Name } });
}

/// <summary>
/// A model of the server's filter input, whose shape is not the element's.
/// </summary>
/// <remarks>
/// A reply's <c>continent</c> is an object with a name; the filter input takes a string filter
/// directly. Declared here rather than borrowed from the example project, so a program meant for
/// profiling pulls in nothing it does not run.
/// </remarks>
internal sealed class CountryFilter
{
    public string? Continent { get; set; }
}
