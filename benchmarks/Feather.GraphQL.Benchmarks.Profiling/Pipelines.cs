using Feather.GraphQL.Benchmarks;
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
    /// <summary>What every pipeline here is sent through.</summary>
    /// <remarks>
    /// Static, because the compiled queries are. <see cref="Program"/> assigns it the same client
    /// it hands the phases, before any of them runs.
    /// </remarks>
    [GraphQLQueryAcceptor]
    public static HttpClient Client { get; set; } = null!;

    private const string ContinentCode = "EU";

    /// <summary>
    /// The query as a compiled chain.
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
