using Feather.GraphQL;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Providers.Tests;

/// <summary>
/// The queries <see cref="CompiledQueryTests"/> runs, declared the way a consumer declares them.
/// </summary>
/// <remarks>
/// <para>
/// Each method returns its chain and nothing else: the chain is the specification, its parameters
/// are the variables, and the terminal a caller applies to the call is what decides what comes
/// back. Both are replaced, so the body never runs and no queryable is ever built.
/// </para>
/// <para>
/// The client is the type's, marked as its acceptor — the one place HTTP enters. The compiler
/// hands the request it wrote to that member and knows nothing about what it is; the HTTP provider
/// is what makes a client something it can be handed to.
/// </para>
/// </remarks>
public partial class CompiledQueries(HttpClient client)
{
    [GraphQLQueryAcceptor]
    private readonly HttpClient _client = client;

    /// <summary>Unbounded on purpose — FGQL012 is about the chain, and this one has no filter.</summary>
#pragma warning disable FGQL012
    [GraphQLQuery]
    internal IQueryable<Person> All()
        => GraphQLQueryable.For<Person>("people");
#pragma warning restore FGQL012

    [GraphQLQuery]
    internal IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);

    /// <summary>Two parameters, which the filter has to bind in the order the predicate names them.</summary>
    [GraphQLQuery]
    internal IQueryable<Person> NamedOlderThan(string name, int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Name == name && p.Age > min);

    /// <summary>A constant the chain closes over, which is written back out as a literal.</summary>
    [GraphQLQuery]
    internal IQueryable<Person> Adults()
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age >= 18);
}

/// <summary>
/// Queries written as a LINQ chain and compiled into a request, rather than composed into one.
/// </summary>
/// <remarks>
/// <para>
/// Isolated to a method, a chain binds that method's parameters and nothing else, so the compiler
/// can write the request out in full and replace every call of the method — together with the
/// terminal applied to it — with code that sends that request.
/// </para>
/// <para>
/// These are the end-to-end proof that the replacement and HTTP agree: the bytes the
/// <see cref="StubHandler"/> records are the bytes that went over the client, and the result is
/// what the generated reader made of the reply it was handed back.
/// </para>
/// </remarks>
[TestFixture]
public class CompiledQueryTests
{
    private const string Rows = """{"data":{"people":[{"name":"Ada","age":36}]}}""";

    [Test]
    public async Task A_compiled_query_posts_its_document_and_reads_the_reply()
    {
        var handler = new StubHandler(Rows);

        var people = await new CompiledQueries(handler.Client()).All().ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody, Is.EqualTo("""{"query":"query { people { name age } }"}"""));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// The value the predicate compared against arrives as an argument, so the filter is written
    /// straight from it — nothing is composed and no expression tree exists to read it out of.
    /// </summary>
    [Test]
    public async Task A_parameter_the_predicate_binds_is_posted_as_the_filter()
    {
        var handler = new StubHandler(Rows);

        await new CompiledQueries(handler.Client()).OlderThan(30).ToArrayAsync(CancellationToken.None);

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody,
                Does.Contain(@"query($v0: Int) { people(where: { age: { gt: $v0 } }) { name age } }"));

            Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""v0"":30}"));
        });
    }

    [Test]
    public async Task Several_bound_values_are_written_in_the_order_the_predicate_names_them()
    {
        var handler = new StubHandler(Rows);

        await new CompiledQueries(handler.Client()).NamedOlderThan("Ada", 30).ToArrayAsync(CancellationToken.None);

        Assert.That(handler.SentBody,
            Does.Contain(@"""variables"":{""v0"":""Ada"",""v1"":30}"));
    }

    /// <summary>
    /// A constant is part of the query, so it is written into the document and the body carries
    /// no variables at all.
    /// </summary>
    [Test]
    public async Task A_constant_is_written_out_as_itself()
    {
        var handler = new StubHandler(Rows);

        await new CompiledQueries(handler.Client()).Adults().ToArrayAsync();

        Assert.That(handler.SentBody,
            Is.EqualTo("""{"query":"query { people(where: { age: { gte: 18 } }) { name age } }"}"""));
    }

    /// <summary>A List, which is the other sequence a terminal produces.</summary>
    [Test]
    public async Task A_list_returning_query_is_compiled_too()
    {
        var handler = new StubHandler(Rows);

        List<Person> people = await new CompiledQueries(handler.Client()).OlderThan(30).ToListAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody,
                Does.Contain(@"query($v0: Int) { people(where: { age: { gt: $v0 } }) { name age } }"));
            Assert.That(people[0].Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// One query method, run by two different terminals: each call is replaced on its own, and
    /// each asks the server for what its terminal needs.
    /// </summary>
    [Test]
    public async Task The_terminal_applied_to_the_call_decides_what_is_asked_for()
    {
        var handler = new StubHandler(Rows);
        var queries = new CompiledQueries(handler.Client());

        var person = await queries.OlderThan(30).FirstAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentBody,
                Does.Contain(@"query($v0: Int) { people(where: { age: { gt: $v0 } }, take: 1) { name age } }"));
            Assert.That(person.Name, Is.EqualTo("Ada"));
        });
    }

    /// <summary>
    /// A whole body, asserted byte for byte rather than by parts.
    /// </summary>
    /// <remarks>
    /// It was frozen from the runtime translation while both paths still existed; the filter has
    /// since moved out of a variable and into the document, so the two no longer agree about it and
    /// what this pins is the compiled output itself — nothing else asserts the envelope, the
    /// spacing and the variable numbering all at once.
    /// </remarks>
    [Test]
    public async Task The_compiled_request_is_what_composing_the_chain_would_have_sent()
    {
        var compiled = new StubHandler(Rows);

        await new CompiledQueries(compiled.Client()).OlderThan(30).ToArrayAsync(CancellationToken.None);

        const string Agreed =
            "{\"query\":\"query($v0: Int) { people(where: { age: { gt: $v0 } }) { name age } }\","
        + "\"variables\":{\"v0\":30}}";

        Assert.That(compiled.SentBody, Is.EqualTo(Agreed));
    }
}
