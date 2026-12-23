using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using TInvestPortfolio.Infrastructure.Configuration;
using TInvestPortfolio.Infrastructure.TInvest;

namespace TInvestPortfolio.Infrastructure.Tests;

internal sealed class TInvestTestHandler(Func<string, JsonElement, HttpResponseMessage> respond) : HttpMessageHandler
{
    public ConcurrentQueue<(string Method, JsonElement Body)> Requests { get; } = new();

    public TInvestClient CreateClient(TimeProvider? timeProvider = null)
    {
        var http = new HttpClient(this) { BaseAddress = new Uri("https://test.invalid") };
        return new TInvestClient(http, Options.Create(new TInvestOptions { Token = "test-token" }), timeProvider);
    }

    public static HttpResponseMessage Json(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        if (request.Headers.Authorization?.ToString() != "Bearer test-token")
        {
            return new HttpResponseMessage(HttpStatusCode.Unauthorized);
        }

        var method = request.RequestUri!.Segments.Last();
        var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken);
        Requests.Enqueue((method, body));
        return respond(method, body);
    }
}
