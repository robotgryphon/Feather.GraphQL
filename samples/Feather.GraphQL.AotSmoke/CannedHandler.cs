using System.Net;
using System.Text;

namespace Feather.GraphQL.AotSmoke;

/// <summary>Answers every request from one canned reply.</summary>
internal sealed class CannedHandler(string json) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
        => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
}