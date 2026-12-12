using System.Net;
using Feather.GraphQL;
using Feather.GraphQL.Http;
using Feather.GraphQL.Linq.Query;

namespace Feather.GraphQL.Linq.Providers.Tests;

/// <summary>The queries <see cref="HttpTransportTests"/> sends, one of each form.</summary>
public partial class TransportQueries(HttpClient client)
{
    [GraphQLQueryAcceptor]
    private readonly HttpClient _client = client;

    [GraphQLQuery]
    internal IQueryable<Person> OlderThan(int min)
        => GraphQLQueryable.For<Person>("people").Where(p => p.Age > min);

    [GraphQLQuery]
    internal IQueryable<Person> PagedOlderThan(int min)
        => GraphQLQueryable.For<Person>("people", o => o.Paging = PagingKind.Offset)
            .Where(p => p.Age > min);

    [GraphQLQuery("query { people { name age } }")]
    public partial Task<Person[]> AllAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// What the HTTP provider adds to a compiled query: where it is posted, and what a failed reply
/// becomes.
/// </summary>
/// <remarks>
/// <para>
/// The compiler hands a request and a reader to the acceptor and knows nothing past that. Everything
/// asserted here is therefore the provider's: the request goes to the client's
/// <see cref="HttpClient.BaseAddress"/> with the client's own configuration, and a reply that is not
/// an answer — errors, a failing status, no <c>data</c> — is reported as
/// <see cref="GraphQLHttpException"/>, the same for a chain as for a document.
/// </para>
/// <para>
/// There is no endpoint to configure: a client pointed at the server is all there is. A path under
/// the server goes in the base address.
/// </para>
/// </remarks>
[TestFixture]
public class HttpTransportTests
{
    private const string Rows = """{"data":{"people":[{"name":"Ada","age":36}]}}""";

    private const string Errors = """{"errors":[{"message":"Cannot query field 'age' on type 'Person'."}]}""";

    // ---- where it goes -----------------------------------------------------------------------

    [Test]
    public async Task A_chain_is_posted_to_the_clients_base_address()
    {
        var handler = new StubHandler(Rows);

        await new TransportQueries(handler.Client("https://example.test/graphql")).OlderThan(30).ToArrayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentRequest!.Method, Is.EqualTo(HttpMethod.Post));
            Assert.That(handler.SentRequest.RequestUri, Is.EqualTo(new Uri("https://example.test/graphql")));
        });
    }

    [Test]
    public async Task A_document_is_posted_to_the_clients_base_address()
    {
        var handler = new StubHandler(Rows);

        await new TransportQueries(handler.Client("https://example.test/api/graphql/")).AllAsync();

        Assert.That(handler.SentRequest!.RequestUri, Is.EqualTo(new Uri("https://example.test/api/graphql/")));
    }

    /// <summary>
    /// The body is sent as JSON and the reply is asked for as GraphQL, which is what lets a server
    /// that serves the GraphQL media type answer with it.
    /// </summary>
    [Test]
    public async Task The_request_is_json_and_asks_for_a_graphql_reply()
    {
        var handler = new StubHandler(Rows);

        await new TransportQueries(handler.Client()).OlderThan(30).ToArrayAsync();

        Assert.Multiple(() =>
        {
            Assert.That(handler.SentRequest!.Content!.Headers.ContentType!.MediaType, Is.EqualTo("application/json"));
            Assert.That(handler.SentRequest.Headers.Accept.Select(a => a.MediaType),
                Does.Contain("application/graphql-response+json"));
        });
    }

    /// <summary>
    /// What the client was configured with travels with every query — the reason the acceptor is a
    /// client rather than an address.
    /// </summary>
    [Test]
    public async Task The_clients_own_headers_go_with_the_request()
    {
        var handler = new StubHandler(Rows);
        var client = handler.Client();
        client.DefaultRequestHeaders.Authorization = new("Bearer", "token");

        await new TransportQueries(client).AllAsync();

        Assert.That(handler.SentRequest!.Headers.Authorization?.ToString(), Is.EqualTo("Bearer token"));
    }

    /// <summary>A client with no base address has nowhere to post, and says so before sending.</summary>
    [Test]
    public void A_client_with_no_base_address_cannot_send()
    {
        var handler = new StubHandler(Rows);

        Assert.ThrowsAsync<InvalidOperationException>(
            async () => await new TransportQueries(handler.RootlessClient()).OlderThan(30).ToArrayAsync());

        Assert.That(handler.SentBody, Is.Null);
    }

    // ---- what a failed reply becomes --------------------------------------------------------

    /// <summary>
    /// A server reports a failed query with 200 and an <c>errors</c> array far more often than with
    /// a failing status, so errors are looked at first and their messages are what the caller reads.
    /// </summary>
    [Test]
    public void An_errors_reply_to_a_chain_is_a_graphql_http_exception()
    {
        var handler = new StubHandler(Errors);

        var thrown = Assert.ThrowsAsync<GraphQLHttpException>(
            async () => await new TransportQueries(handler.Client()).OlderThan(30).ToArrayAsync());

        Assert.Multiple(() =>
        {
            Assert.That(thrown.Errors.Select(e => e.Message),
                Is.EqualTo(new[] { "Cannot query field 'age' on type 'Person'." }));
            Assert.That(thrown.Response.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        });
    }

    [Test]
    public void An_errors_reply_to_a_document_is_a_graphql_http_exception()
    {
        var handler = new StubHandler(Errors);

        var thrown = Assert.ThrowsAsync<GraphQLHttpException>(
            async () => await new TransportQueries(handler.Client()).AllAsync());

        Assert.That(thrown.Errors, Has.Length.EqualTo(1));
    }

    /// <summary>
    /// Errors that arrive with a failing status are still errors: the status is on the exception's
    /// response, and the server's own message is what it says.
    /// </summary>
    [Test]
    public void A_failing_status_with_errors_is_a_graphql_http_exception()
    {
        var handler = new StubHandler(Errors, HttpStatusCode.BadRequest);

        var thrown = Assert.ThrowsAsync<GraphQLHttpException>(
            async () => await new TransportQueries(handler.Client()).OlderThan(30).ToArrayAsync());

        Assert.Multiple(() =>
        {
            Assert.That(thrown.Response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
            Assert.That(thrown.Errors, Has.Length.EqualTo(1));
        });
    }

    /// <summary>
    /// A failing status with nothing GraphQL in the reply — a gateway's error page, say — is the
    /// status's failure, reported as HTTP reports it.
    /// </summary>
    [Test]
    public void A_failing_status_with_no_graphql_reply_fails_on_the_status()
    {
        var handler = new StubHandler("{}", HttpStatusCode.BadGateway);

        var thrown = Assert.CatchAsync<HttpRequestException>(
            async () => await new TransportQueries(handler.Client()).AllAsync());

        Assert.That(thrown.StatusCode, Is.EqualTo(HttpStatusCode.BadGateway));
    }

    /// <summary>A success with no <c>data</c> has nothing to return and no reason why, which is a failure too.</summary>
    [Test]
    public void A_reply_with_no_data_is_a_graphql_http_exception()
    {
        var handler = new StubHandler("""{"data":null}""");

        var thrown = Assert.ThrowsAsync<GraphQLHttpException>(
            async () => await new TransportQueries(handler.Client()).OlderThan(30).ToArrayAsync());

        Assert.That(thrown.Errors, Is.Empty);
    }

    /// <summary>
    /// A count whose reply has no <c>totalCount</c> carried no answer, and is reported as any other
    /// reply without one.
    /// </summary>
    /// <remarks>
    /// The count's reader says so by reporting no data, which is what lets the transport — and not
    /// the generated code — decide what that failure is. Over HTTP it is the same exception a
    /// missing <c>data</c> is.
    /// </remarks>
    [Test]
    public void A_count_reply_without_a_total_is_a_graphql_http_exception()
    {
        var handler = new StubHandler("""{"data":{"people":{}}}""");

        Assert.ThrowsAsync<GraphQLHttpException>(
            async () => await new TransportQueries(handler.Client()).PagedOlderThan(30).CountAsync());
    }
}
