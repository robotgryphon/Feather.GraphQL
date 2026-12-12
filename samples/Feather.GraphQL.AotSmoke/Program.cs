using Feather.GraphQL;
using Feather.GraphQL.Http;
using Feather.GraphQL.Linq.Query;
// ReSharper disable UseConfigureAwaitFalse

namespace Feather.GraphQL.AotSmoke;

/// <summary>
/// Runs one of each surface under NativeAOT, against a canned reply.
/// </summary>
/// <remarks>
/// <para>
/// Not a benchmark and not a test — a published binary that either works or does not. Every AOT
/// claim this library makes was architectural until this ran: no project set <c>PublishAot</c>,
/// so nothing had ever proved that a compiled query survives trimming and native compilation.
/// </para>
/// <para>
/// The transport is canned so the program needs no network and no server. What is being proved is
/// that the generated readers, the generated bodies and the reply path all work once the runtime
/// can no longer reflect over anything.
/// </para>
/// </remarks>
internal static partial class Program
{
    private const string Reply =
        """{"data":{"countries":[{"name":"Andorra","continent":{"name":"Europe"}},"""
        + """{"name":"Japan","continent":{"name":"Asia"}}]}}""";

    /// <summary>What every compiled query here is sent through.</summary>
    /// <remarks>
    /// The compiler writes the request; this is what it hands it to. Static, because the queries
    /// are, and assigned in <see cref="Main"/> before any of them runs.
    /// </remarks>
    [GraphQLQueryAcceptor]
    private static HttpClient _client = null!;

    private static async Task<int> Main()
    {
        using var handler = new CannedHandler(Reply);
        using var client = new HttpClient(handler);
        client.BaseAddress = new Uri("https://example.test/");

        _client = client;

        int failures = 0;

        failures += Check("compiled chain", (await Countries().ToArrayAsync()).Length == 2);
        failures += Check("declared document", (await DeclaredAsync()).Length == 2);
        failures += Check("hand-written string", (await StringAsync(client)).Countries.Length == 2);

        Console.WriteLine(failures == 0 ? "AOT smoke: OK" : $"AOT smoke: {failures} FAILED");

        return failures;
    }

    /// <summary>A chain the compiler writes out in full.</summary>
    /// <remarks>
    /// The body never runs: every terminal applied to a call of this is replaced by the compiled
    /// request, sent through <see cref="_client"/>.
    /// </remarks>
    [GraphQLQuery]
    private static IQueryable<Country> Countries()
        => GraphQLQueryable.For<Country>("countries")
            .Select(c => new Country { Name = c.Name, Continent = new Continent { Name = c.Continent.Name } });

    /// <summary>A document written by hand, implemented by the compiler.</summary>
    [GraphQLQuery("query { countries { name continent { name } } }")]
    private static partial Task<Country[]> DeclaredAsync(CancellationToken cancellationToken = default);

    /// <summary>The string path: a document sent as-is, read through a declared contract.</summary>
    private static async Task<CountriesData> StringAsync(HttpClient client)
    {
        using var response = await client.SendGraphQLQueryAsync(
            "query { countries { name continent { name } } }");

        return await response.ReadGraphQLAsync<CountriesData>();
    }

    private static int Check(string what, bool ok)
    {
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")}  {what}");

        return ok ? 0 : 1;
    }
}
