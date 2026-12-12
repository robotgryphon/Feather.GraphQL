using Feather.GraphQL;

namespace Feather.GraphQL.Linq.Providers.Tests;

/// <summary>
/// Declared queries in the shapes a consumer will actually write them in.
/// </summary>
/// <remarks>
/// Every one of these is a way the generated implementation can fail to match the declaration it
/// is implementing — an optional parameter, a nullable one, no token, another awaitable, a type
/// nested in another. A mismatch is a compile error in the consumer's own assembly, so the test is
/// that this file builds at all; the assertions are there to prove the body it wrote also works.
/// </remarks>
public partial class DeclaredShapeQueries(HttpClient client)
{
    [GraphQLQueryAcceptor]
    private readonly HttpClient _client = client;

    /// <summary>An optional token, which the declaration gives a default and the body must not.</summary>
    [GraphQLQuery("query { people { name age } }")]
    public partial Task<Person[]> OptionalTokenAsync(CancellationToken cancellationToken = default);

    /// <summary>A nullable parameter, whose annotation the implementation has to keep.</summary>
    [GraphQLQuery("query($name: String) { people(where: { name: { eq: $name } }) { name age } }")]
    public partial Task<Person[]> ByNullableNameAsync(string? name, CancellationToken cancellationToken = default);

    /// <summary>No cancellation token at all, and so no parameters at all.</summary>
    [GraphQLQuery("query { people { name age } }")]
    public partial Task<Person[]> NoTokenAsync();

    /// <summary>A ValueTask, which is the other awaitable the generator accepts.</summary>
    [GraphQLQuery("query { people { name age } }")]
    public partial ValueTask<Person[]> ValueTaskAsync();

    /// <summary>A private declaration, whose accessibility the implementation has to repeat.</summary>
    [GraphQLQuery("query { people { name age } }")]
    private partial Task<Person[]> HiddenAsync();

    public Task<Person[]> ThroughHiddenAsync() => HiddenAsync();
}

[TestFixture]
public class DeclaredQueryShapeTests
{
    private const string Rows = """{"data":{"people":[{"name":"Ada","age":36}]}}""";

    private static DeclaredShapeQueries Over(StubHandler handler) => new(handler.Client());

    [Test]
    public async Task An_optional_token_is_honoured()
        => Assert.That((await Over(new StubHandler(Rows)).OptionalTokenAsync())[0].Name, Is.EqualTo("Ada"));

    [Test]
    public async Task A_nullable_parameter_is_posted()
    {
        var handler = new StubHandler(Rows);

        await Over(handler).ByNullableNameAsync(null);

        Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""name"":null}"));
    }

    [Test]
    public async Task A_query_with_no_token_works()
        => Assert.That((await Over(new StubHandler(Rows)).NoTokenAsync())[0].Name, Is.EqualTo("Ada"));

    [Test]
    public async Task A_value_task_return_works()
        => Assert.That((await Over(new StubHandler(Rows)).ValueTaskAsync())[0].Name, Is.EqualTo("Ada"));

    [Test]
    public async Task A_private_declaration_works()
        => Assert.That((await Over(new StubHandler(Rows)).ThroughHiddenAsync())[0].Name, Is.EqualTo("Ada"));

    /// <summary>
    /// A token is passed through to the client, so a cancelled one stops the request rather than
    /// being dropped on the way.
    /// </summary>
    [Test]
    public void A_cancelled_token_reaches_the_request()
    {
        var handler = new StubHandler(Rows);

        Assert.CatchAsync<OperationCanceledException>(
            async () => await Over(handler).OptionalTokenAsync(new CancellationToken(canceled: true)));

        Assert.That(handler.SentBody, Is.Null, "the request was sent although its token was cancelled");
    }
}

/// <summary>
/// A second containing type, which is what makes the generator emit more than one group.
/// </summary>
/// <remarks>
/// <para>
/// Worth its own type rather than another method above it: the methods and the variable structs
/// they name are numbered by two separate walks, and nothing proves those walks agree until the
/// grouping puts them in different orders.
/// </para>
/// <para>
/// Static, so its acceptor is too — a static query has no instance to reach a field through. The
/// test sets it before calling, which is safe only because this project's fixtures run one test
/// at a time.
/// </para>
/// </remarks>
public static partial class DeclaredQueriesElsewhere
{
    [GraphQLQueryAcceptor]
    internal static HttpClient Client { get; set; } = null!;

    [GraphQLQuery("query($min: Int!) { people(where: { age: { gt: $min } }) { name age } }")]
    public static partial Task<Person[]> OlderThanAsync(int min);
}

/// <summary>
/// A query declared in a type nested inside another, both partial.
/// </summary>
/// <remarks>
/// The generated part has to reopen every containing type, in order, as they were declared.
/// </remarks>
public partial class DeclaredOuter
{
    public partial class Inner(HttpClient client)
    {
        [GraphQLQueryAcceptor]
        private readonly HttpClient _client = client;

        [GraphQLQuery("query { people { name age } }")]
        public partial Task<Person[]> AllAsync();
    }
}

[TestFixture]
public class DeclaredQueriesElsewhereTests
{
    [Test]
    public async Task A_query_in_another_type_posts_its_own_variables()
    {
        var handler = new StubHandler("""{"data":{"people":[{"name":"Ada","age":36}]}}""");
        DeclaredQueriesElsewhere.Client = handler.Client();

        await DeclaredQueriesElsewhere.OlderThanAsync(21);

        Assert.That(handler.SentBody, Does.Contain(@"""variables"":{""min"":21}"));
    }

    [Test]
    public async Task A_query_in_a_nested_type_is_implemented()
    {
        var handler = new StubHandler("""{"data":{"people":[{"name":"Ada","age":36}]}}""");

        var people = await new DeclaredOuter.Inner(handler.Client()).AllAsync();

        Assert.That(people[0].Name, Is.EqualTo("Ada"));
    }
}
