using Feather.GraphQL;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Providers.Tests;

/// <summary>
/// The shape nearly every real caller has: a client injected once into a constructor, and a
/// handful of queries over it.
/// </summary>
/// <remarks>
/// <para>
/// A primary constructor's parameter cannot be the acceptor itself — the part the compiler adds
/// is another declaration of the type and cannot see it — so it is assigned to a field, and the
/// field is marked. That is the whole of the ceremony.
/// </para>
/// <para>
/// Both ways of running a chain live side by side here, as they would in a service: one the
/// service's own public method runs, and one a caller applies the terminal to. They reach the
/// client the same way, through the one member the type marked.
/// </para>
/// </remarks>
public partial class CountryService(HttpClient client)
{
    [GraphQLQueryAcceptor]
    private readonly HttpClient _client = client;

    [GraphQLQuery]
    private IQueryable<Person> Everyone() => GraphQLQueryable.For<Person>("people");

    /// <summary>No client parameter, and no mention of one: the type holds it.</summary>
    public Task<Person[]> AllAsync(CancellationToken cancellationToken = default)
        => Everyone().ToArrayAsync(cancellationToken);

    [GraphQLQuery]
    private IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);

    /// <summary>
    /// The public face of the chain above: the terminal applied straight to the call, inside the
    /// service, so the caller never sees a queryable at all.
    /// </summary>
    public Task<Person[]> OlderThanAsync(int min, CancellationToken cancellationToken = default)
        => OlderThan(min).ToArrayAsync(cancellationToken);
}

/// <summary>A service assigning its client in an ordinary constructor, rather than a primary one.</summary>
public partial class FieldAcceptorQueries
{
    [GraphQLQueryAcceptor]
    private readonly HttpClient _client;

    public FieldAcceptorQueries(HttpClient client) => _client = client;

    [GraphQLQuery]
    private IQueryable<Person> Everyone() => GraphQLQueryable.For<Person>("people");

    /// <summary>A chain the type runs itself, so the terminal is applied inside it.</summary>
    public Task<Person[]> AllAsync(CancellationToken cancellationToken = default)
        => Everyone().ToArrayAsync(cancellationToken);

    [GraphQLQuery]
    internal IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);
}

/// <summary>A client held in a property, which is the other member an acceptor may be.</summary>
public partial class PropertyAcceptorQueries(HttpClient client)
{
    [GraphQLQueryAcceptor]
    internal HttpClient Client { get; } = client;

    [GraphQLQuery]
    private IQueryable<Person> Everyone() => GraphQLQueryable.For<Person>("people");

    /// <summary>A chain the type runs itself, so the terminal is applied inside it.</summary>
    public Task<Person[]> AllAsync(CancellationToken cancellationToken = default)
        => Everyone().ToArrayAsync(cancellationToken);

    [GraphQLQuery]
    internal IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);
}

/// <summary>
/// A static client in a field, read by static queries.
/// </summary>
/// <remarks>
/// A static query has no instance to reach an instance member through, so its acceptor is static
/// too. The tests assign it before calling, which is safe only because this project's fixtures run
/// one test at a time.
/// </remarks>
public static partial class StaticFieldQueries
{
    [GraphQLQueryAcceptor]
    internal static HttpClient Client = null!;

    [GraphQLQuery]
    private static IQueryable<Person> Everyone() => GraphQLQueryable.For<Person>("people");

    public static Task<Person[]> AllAsync(CancellationToken cancellationToken = default)
        => Everyone().ToArrayAsync(cancellationToken);

    [GraphQLQuery]
    internal static IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);
}

/// <summary>The same, with the static client in a property.</summary>
public static partial class StaticPropertyQueries
{
    [GraphQLQueryAcceptor]
    internal static HttpClient Client { get; set; } = null!;

    [GraphQLQuery]
    private static IQueryable<Person> Everyone() => GraphQLQueryable.For<Person>("people");

    public static Task<Person[]> AllAsync(CancellationToken cancellationToken = default)
        => Everyone().ToArrayAsync(cancellationToken);

    [GraphQLQuery]
    internal static IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);
}

/// <summary>
/// Instance queries over a static client: the one mix that needs no instance to reach the
/// acceptor, so it is allowed where the reverse is not.
/// </summary>
public partial class InstanceOverStaticQueries
{
    [GraphQLQueryAcceptor]
    internal static HttpClient Client = null!;

    [GraphQLQuery]
    private IQueryable<Person> Everyone() => GraphQLQueryable.For<Person>("people");

    /// <summary>A chain the type runs itself, so the terminal is applied inside it.</summary>
    public Task<Person[]> AllAsync(CancellationToken cancellationToken = default)
        => Everyone().ToArrayAsync(cancellationToken);

    [GraphQLQuery]
    internal IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);
}

/// <summary>
/// Queries in a service class, over the client the class was given.
/// </summary>
/// <remarks>
/// Each supported way of holding that client — an instance field, an instance property, a static
/// field or property, and a primary constructor assigning to a marked field — run end to end, with
/// the terminal applied inside the type and outside it. What is asserted is that the request went over that client: its handler is the
/// one that recorded the body.
/// </remarks>
[TestFixture]
public class AcceptorTests
{
    private const string Rows = """{"data":{"people":[{"name":"Ada","age":36}]}}""";

    private const string All = """{"query":"query { people { name age } }"}""";

    private const string OlderThanThirty =
        "{\"query\":\"query($v0: Int) { people(where: { age: { gt: $v0 } }) { name age } }\","
        + "\"variables\":{\"v0\":30}}";

    // ---- a service with a primary constructor ------------------------------------------------

    [Test]
    public async Task A_chain_the_service_runs_uses_the_client_its_type_was_built_with()
    {
        var handler = new StubHandler(Rows);
        var service = new CountryService(handler.Client());

        var people = await service.AllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(All));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// A chain run from inside the service, by a public method that applies the terminal to the
    /// private query's call.
    /// </summary>
    [Test]
    public async Task A_filtered_chain_the_service_runs_uses_the_same_client()
    {
        var handler = new StubHandler(Rows);
        var service = new CountryService(handler.Client());

        var people = await service.OlderThanAsync(30);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(OlderThanThirty));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// Each instance sends through its own client: the acceptor is read from the receiver of the
    /// call, not captured once for the type.
    /// </summary>
    [Test]
    public async Task Two_instances_send_through_their_own_clients()
    {
        var first = new StubHandler(Rows);
        var second = new StubHandler("""{"data":{"people":[{"name":"Alan","age":41}]}}""");

        var ada = await new CountryService(first.Client()).OlderThanAsync(30);
        var alan = await new CountryService(second.Client()).AllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(ada[0].Name, Is.EqualTo("Ada"));
            Assert.That(alan[0].Name, Is.EqualTo("Alan"));
            Assert.That(first.SentBody, Is.EqualTo(OlderThanThirty));
            Assert.That(second.SentBody, Is.EqualTo(All));
        });
    }

    // ---- an instance field -------------------------------------------------------------------

    [Test]
    public async Task A_field_acceptor_carries_a_chain_run_inside_the_type()
    {
        var handler = new StubHandler(Rows);

        var people = await new FieldAcceptorQueries(handler.Client()).AllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(All));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// A chain whose terminal is applied outside the type: the call is replaced wherever it is,
    /// and reaches the acceptor through the instance it was called on.
    /// </summary>
    [Test]
    public async Task A_field_acceptor_carries_a_chain_called_from_outside()
    {
        var handler = new StubHandler(Rows);

        var people = await new FieldAcceptorQueries(handler.Client()).OlderThan(30).ToArrayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(OlderThanThirty));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    // ---- an instance property ----------------------------------------------------------------

    [Test]
    public async Task A_property_acceptor_carries_a_chain_run_inside_the_type()
    {
        var handler = new StubHandler(Rows);

        var people = await new PropertyAcceptorQueries(handler.Client()).AllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(All));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    [Test]
    public async Task A_property_acceptor_carries_a_chain()
    {
        var handler = new StubHandler(Rows);

        var people = await new PropertyAcceptorQueries(handler.Client()).OlderThan(30).ToArrayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(OlderThanThirty));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    // ---- static acceptors --------------------------------------------------------------------

    [Test]
    public async Task A_static_field_acceptor_carries_a_chain_run_inside_the_type()
    {
        var handler = new StubHandler(Rows);
        StaticFieldQueries.Client = handler.Client();

        var people = await StaticFieldQueries.AllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(All));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    [Test]
    public async Task A_static_field_acceptor_carries_a_chain()
    {
        var handler = new StubHandler(Rows);
        StaticFieldQueries.Client = handler.Client();

        var people = await StaticFieldQueries.OlderThan(30).ToArrayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(OlderThanThirty));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    [Test]
    public async Task A_static_property_acceptor_carries_a_chain_run_inside_the_type()
    {
        var handler = new StubHandler(Rows);
        StaticPropertyQueries.Client = handler.Client();

        var people = await StaticPropertyQueries.AllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(All));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    [Test]
    public async Task A_static_property_acceptor_carries_a_chain()
    {
        var handler = new StubHandler(Rows);
        StaticPropertyQueries.Client = handler.Client();

        var people = await StaticPropertyQueries.OlderThan(30).ToArrayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo(OlderThanThirty));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// The acceptor is read when the query runs, not when the type is first touched: reassigning
    /// a static client redirects the next query.
    /// </summary>
    [Test]
    public async Task A_static_acceptor_is_read_on_every_call()
    {
        var before = new StubHandler(Rows);
        var after = new StubHandler(Rows);

        StaticFieldQueries.Client = before.Client();
        await StaticFieldQueries.OlderThan(30).ToArrayAsync();

        StaticFieldQueries.Client = after.Client();
        await StaticFieldQueries.AllAsync();

        Assert.Multiple(() =>
        {
            Assert.That(before.SentBody, Is.EqualTo(OlderThanThirty));
            Assert.That(after.SentBody, Is.EqualTo(All));
        });
    }

    [Test]
    public async Task Instance_queries_may_send_through_a_static_acceptor()
    {
        var handler = new StubHandler(Rows);
        InstanceOverStaticQueries.Client = handler.Client();
        var queries = new InstanceOverStaticQueries();

        await queries.OlderThan(30).ToArrayAsync();
        Assert.That(handler.SentBody, Is.EqualTo(OlderThanThirty));

        await queries.AllAsync();
        Assert.That(handler.SentBody, Is.EqualTo(All));
    }
}
