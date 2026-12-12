using System.Text.Json;
using BenchmarkDotNet.Attributes;
using Feather.GraphQL.Linq.Filtering;
using Feather.GraphQL.Linq.Query;
using GraphQL;
using GraphQL.Client.Http;
using GraphQL.Client.Serializer.SystemTextJson;
// ReSharper disable UseConfigureAwaitFalse
// ReSharper disable InconsistentNaming

namespace Feather.GraphQL.Benchmarks;

/// <summary>
/// Every way this library has of asking the same question, and GraphQL.Client asking it too.
/// </summary>
[MemoryDiagnoser]
[WarmupCount(1)]
public partial class ClientComparison
{
    private const string ContinentCode = "EU";

    /// <summary>What GraphQL.Client is handed: the document the compiled rows print.</summary>
    /// <remarks>Written out here because that library sends a string.</remarks>
    private const string Query =
        "query Countries { countries { name continent { name } } }";

    private CannedTransport _transport = null!;

    /// <summary>What the compiled rows are sent through.</summary>
    /// <remarks>
    /// A client of its own over the same canned transport GraphQL.Client is given, so the only
    /// difference between the rows is who wrote the request and who reads the reply.
    /// </remarks>
    [GraphQLQueryAcceptor]
    private HttpClient _feather = null!;

    private HttpClient _shared = null!;
    private GraphQLHttpClient _other = null!;

    /// <summary>How many rows the canned reply carries.</summary>
    [Params(1, 25)]
    public int Rows { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        // Exactly the fields every row's document names, so no row is charged for reading
        // something another row was never asked for.
        _transport = new CannedTransport(Payloads.NestedBody(Rows));
        _feather = _transport.Client();
        _shared = _transport.Client();

        var options = new JsonSerializerOptions
        {
            TypeInfoResolver = BenchmarkSerializerContext.Default,
            PropertyNameCaseInsensitive = true
        };

        _other = new GraphQLHttpClient(
            new GraphQLHttpClientOptions { EndPoint = _shared.BaseAddress },
            new SystemTextJsonSerializer(options),
            _shared);
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        // Disposes _shared with it: GraphQLHttpClient owns the HttpClient it is constructed with.
        _other.Dispose();
        _feather.Dispose();
        _transport.Dispose();
    }

    // ---- compiled: [GraphQLQuery] over a chain -------------------------------------------------

    /// <summary>
    /// The query written as LINQ and compiled.
    /// </summary>
    /// <remarks>
    /// The row that says what the LINQ surface costs once the compiler has had it: the document is
    /// printed at build time, the variables payload is written from the method's own parameters,
    /// and the reply is read by a reader generated for this query's shape. Nothing is composed at
    /// run time. The baseline, because it is the least a request can be.
    /// </remarks>
    [Benchmark(Baseline = true, Description = "Feather: LINQ compiled")]
    public async Task<int> LinqCompiled()
        => (await Compiled().ToArrayAsync(CancellationToken.None)).Length;

    /// <inheritdoc cref="LinqCompiled"/>
    [Benchmark(Description = "Feather: LINQ compiled (filtered)")]
    public async Task<int> LinqCompiledFiltered()
        => (await CompiledFiltered(ContinentCode).ToArrayAsync(CancellationToken.None)).Length;

    /// <summary>
    /// The chains, isolated. They never run: every terminal applied to a call of them is replaced
    /// by the compiled request, and what is left here is the description the compiler wrote that
    /// request from.
    /// </summary>
    /// <remarks>
    /// The projection is what makes the chain ask for the same fields GraphQL.Client's document names —
    /// an unprojected chain selects the element's own scalars and would never reach into
    /// <c>continent</c>. The filter is written against the server's input model, which is the
    /// shape a real schema forces and the one the compiler has to be able to print.
    /// </remarks>
    [GraphQLQuery]
    private IQueryable<Country> Compiled()
        => GraphQLQueryable.For<Country>("countries")
            .Select(c => new Country { Name = c.Name, Continent = new Continent { Name = c.Continent.Name } });

    /// <inheritdoc cref="Compiled"/>
    [GraphQLQuery]
    private IQueryable<Country> CompiledFiltered(string code)
        => GraphQLQueryable.For<Country>("countries")
            .Where("filter", (CountryFilter c) => c.Continent == code)
            .Select(c => new Country { Name = c.Name, Continent = new Continent { Name = c.Continent.Name } });

    // ---- the other library -------------------------------------------------------------------

    [Benchmark(Description = "GraphQL.Client: send + read")]
    public async Task<int> Other()
    {
        var response = await _other.SendQueryAsync<CountriesData>(new GraphQLRequest(Query));

        return response.Data.Countries.Length;
    }
}

/// <summary>
/// A model of the server's filter input, whose shape is not the element's.
/// </summary>
/// <remarks>
/// A reply's <c>continent</c> is an object with a name; the filter input takes a string filter
/// directly. Declared here rather than borrowed from the example project, which references the
/// published packages and would put a second copy of the library on this compilation.
/// </remarks>
internal sealed class CountryFilter
{
    public string? Continent { get; set; }
}
