using System.Net;
using System.Text;

namespace Feather.GraphQL.AotSmoke;

/// <summary>Answers every request from one canned reply.</summary>
internal sealed class CannedHandler(string json) : HttpMessageHandler
{
    /// <summary>The body of the last request, so a check can read what was sent.</summary>
    public string LastBody { get; private set; } = "";

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        LastBody = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }
}