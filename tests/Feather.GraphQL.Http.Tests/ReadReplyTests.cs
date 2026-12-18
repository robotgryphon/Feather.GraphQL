using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Feather.GraphQL.Http.Tests;

/// <summary>
/// Reading a reply by hand: its <c>data</c> as the caller's type or as raw JSON, or the errors
/// thrown.
/// </summary>
[TestFixture]
public class ReadReplyTests
{
    [Test]
    public async Task Data_reads_into_the_named_type()
    {
        using var response = Reply("""{"data":{"country":{"name":"Estonia"}}}""");

        var data = await response.ReadGraphQLAsync(ReplyContext.Default.CountryData);

        Assert.That(data.Country?.Name, Is.EqualTo("Estonia"));
    }

    [Test]
    public async Task Data_reads_as_raw_json()
    {
        using var response = Reply("""{"extensions":{"cost":1},"data":{"country":{"name":"Estonia"}}}""");

        var data = await response.ReadGraphQLAsync();

        Assert.That(data.GetProperty("country").GetProperty("name").GetString(), Is.EqualTo("Estonia"));
    }

    [Test]
    public void Errors_are_thrown_even_with_200()
    {
        using var response = Reply("""{"data":null,"errors":[{"message":"No such country"}]}""");

        var thrown = Assert.ThrowsAsync<GraphQLHttpException>(
            async () => await response.ReadGraphQLAsync(ReplyContext.Default.CountryData));

        Assert.That(thrown!.Errors.Select(e => e.Message), Is.EqualTo(new[] { "No such country" }));
    }

    [Test]
    public void Errors_after_partial_data_are_thrown()
    {
        using var response = Reply("""{"data":{"country":null},"errors":[{"message":"Partial"}]}""");

        var thrown = Assert.ThrowsAsync<GraphQLHttpException>(async () => await response.ReadGraphQLAsync());

        Assert.That(thrown!.Errors, Has.Length.EqualTo(1));
    }

    [Test]
    public void A_reply_with_no_data_is_thrown()
    {
        using var response = Reply("""{"data":null}""");

        Assert.That(
            async () => await response.ReadGraphQLAsync(ReplyContext.Default.CountryData),
            Throws.TypeOf<GraphQLHttpException>());
    }

    [Test]
    public void A_failing_status_without_errors_is_thrown()
    {
        using var response = Reply("oops", HttpStatusCode.InternalServerError);

        Assert.That(async () => await response.ReadGraphQLAsync(), Throws.TypeOf<HttpRequestException>());
    }

    private static HttpResponseMessage Reply(string json, HttpStatusCode status = HttpStatusCode.OK) => new(status)
    {
        Content = new StringContent(json, Encoding.UTF8, "application/json")
    };
}

public sealed record Country(string? Name);

public sealed record CountryData(Country? Country);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(CountryData))]
internal sealed partial class ReplyContext : JsonSerializerContext;
