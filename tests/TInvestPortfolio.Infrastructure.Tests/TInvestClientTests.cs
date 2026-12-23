using System.Net;
using System.Net.Http.Headers;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using TInvestPortfolio.Infrastructure.TInvest.Models;
using static TInvestPortfolio.Infrastructure.Tests.TInvestTestHandler;

namespace TInvestPortfolio.Infrastructure.Tests;

[TestFixture]
public sealed class TInvestClientTests
{
    private static readonly PortfolioPositionDto Position = new() { InstrumentUid = "current" };

    [TestCase("""{"hasNext":true}""", 1)]
    [TestCase("""{"hasNext":true,"nextCursor":"same"}""", 2)]
    public void GetOperationsAsync_InvalidNextCursor_FailsInsteadOfReturningIncompleteHistory(string page, int count)
    {
        // Arrange
        var calls = 0;
        using var handler = new TInvestTestHandler((_, _) =>
            ++calls <= count ? Json(page) : throw new AssertionException("Unexpected extra request"));
        var client = handler.CreateClient();

        // Act
        var exception = Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await client.GetOperationsAsync("account", Position, ["OPERATION_TYPE_BUY"]).ToListAsync());

        // Assert
        Assert.That(exception!.Message, Does.Contain("cursor"));
        Assert.That(calls, Is.EqualTo(count));
    }

    [Test]
    public async Task GetOperationsAsync_RepeatedRateLimitOnSecondPage_RetriesOnlyThatPage()
    {
        // Arrange
        var clock = new FakeTimeProvider();
        var calls = 0;
        using var handler = new TInvestTestHandler((_, _) => ++calls switch
        {
            1 => Json("""
                {"hasNext":true,"nextCursor":"older","items":[
                  {"id":"first","instrumentUid":"current","type":"OPERATION_TYPE_COUPON","state":"OPERATION_STATE_EXECUTED"}
                ]}
                """),
            2 or 3 => RateLimited(1),
            _ => Json("""{"items":[{"id":"last","instrumentUid":"current","type":"OPERATION_TYPE_COUPON","state":"OPERATION_STATE_EXECUTED"}]}""")
        });
        var client = handler.CreateClient(clock);

        // Act
        var history = client.GetOperationsAsync("id", Position, ["OPERATION_TYPE_COUPON"]).ToListAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        clock.Advance(TimeSpan.FromSeconds(1));
        var operations = await history.AsTask().WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(operations.Select(operation => operation.Id), Is.EqualTo(new[] { "first", "last" }));
            Assert.That(handler.Requests.Skip(1).Select(request => request.Body.GetProperty("cursor").GetString()),
                Is.EqualTo(new[] { "older", "older", "older" }));
        });
    }

    [Test]
    public async Task GetOperationsAsync_CancellationDuringPage_StopsBeforeNextOperation()
    {
        // Arrange
        using var handler = new TInvestTestHandler((_, _) => Json("""
            {"items":[
              {"id":"one","instrumentUid":"current","type":"OPERATION_TYPE_BUY","state":"OPERATION_STATE_EXECUTED"},
              {"id":"two","instrumentUid":"current","type":"OPERATION_TYPE_BUY","state":"OPERATION_STATE_EXECUTED"}
            ]}
            """));
        using var source = new CancellationTokenSource();
        var client = handler.CreateClient();
        await using var operations = client.GetOperationsAsync("id", Position, ["OPERATION_TYPE_BUY"], source.Token)
            .GetAsyncEnumerator();
        await operations.MoveNextAsync();

        // Act
        await source.CancelAsync();

        // Assert
        Assert.ThrowsAsync<OperationCanceledException>(async () => await operations.MoveNextAsync());
    }

    [TestCase("5", "30", 5)]
    [TestCase("Wed, 01 Jan 2025 00:00:07 GMT", null, 7)]
    [TestCase("Tue, 31 Dec 2024 23:59:59 GMT", "2", 3)]
    [TestCase("0", null, 1)]
    [TestCase("300", null, 300)]
    [TestCase("301", "10", 11)]
    [TestCase(null, "4", 5)]
    [TestCase(null, "0", 1)]
    [TestCase(null, null, 60)]
    [TestCase("invalid", "-1", 60)]
    [TestCase(null, "2147483647", 60)]
    public async Task GetAssetAsync_RateLimited_WaitsForServerDelayOrFallback(
        string? retryAfter, string? reset, int seconds)
    {
        // Arrange
        var clock = new FakeTimeProvider(new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
        if (retryAfter is not null)
        {
            limited.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        }

        if (reset is not null)
        {
            limited.Headers.Add("x-ratelimit-reset", reset);
        }

        var calls = 0;
        using var handler = new TInvestTestHandler((_, _) => ++calls == 1
            ? limited
            : Json("""{"asset":{"name":"Company"}}"""));
        var client = handler.CreateClient(clock);

        // Act
        var request = client.GetAssetAsync("asset");
        clock.Advance(TimeSpan.FromSeconds(seconds) - TimeSpan.FromMilliseconds(1));
        var callsBeforeReset = handler.Requests.Count;
        clock.Advance(TimeSpan.FromMilliseconds(1));
        var asset = await request.WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(callsBeforeReset, Is.EqualTo(1));
            Assert.That(asset?.Name, Is.EqualTo("Company"));
            Assert.That(handler.Requests.Select(r => r.Body.GetProperty("id").GetString()),
                Is.EqualTo(new[] { "asset", "asset" }));
        });
    }

    [Test]
    public void GetAssetAsync_PersistentRateLimit_ThrowsAfterThreeRetries()
    {
        // Arrange
        var clock = new FakeTimeProvider();
        using var handler = new TInvestTestHandler((_, _) => RateLimited(1));
        var client = handler.CreateClient(clock);

        // Act
        var request = client.GetAssetAsync("asset");
        for (var i = 0; i < 3; i++)
        {
            clock.Advance(TimeSpan.FromSeconds(1));
        }

        var exception = Assert.ThrowsAsync<HttpRequestException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));

        // Assert
        Assert.That(exception!.StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
        Assert.That(exception.Message, Does.Contain("GetAssetBy"));
        Assert.That(handler.Requests, Has.Count.EqualTo(4));
    }

    [Test]
    public void GetAssetAsync_CanceledDuringPause_DoesNotRetry()
    {
        // Arrange
        var clock = new FakeTimeProvider();
        using var source = new CancellationTokenSource();
        using var handler = new TInvestTestHandler((_, _) => RateLimited(10));
        var client = handler.CreateClient(clock);

        // Act
        var request = client.GetAssetAsync("asset", source.Token);
        source.Cancel();
        clock.Advance(TimeSpan.FromSeconds(10));

        // Assert
        Assert.CatchAsync<OperationCanceledException>(() => request.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [TestCase(HttpStatusCode.Unauthorized)]
    [TestCase(HttpStatusCode.NotFound)]
    [TestCase(HttpStatusCode.InternalServerError)]
    public void GetAssetAsync_OtherHttpError_ThrowsWithoutRetry(HttpStatusCode status)
    {
        // Arrange
        using var handler = new TInvestTestHandler((_, _) => new HttpResponseMessage(status));
        var client = handler.CreateClient();

        // Act
        var exception = Assert.ThrowsAsync<HttpRequestException>(() => client.GetAssetAsync("asset"));

        // Assert
        Assert.That(exception!.StatusCode, Is.EqualTo(status));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [TestCase(HttpStatusCode.TooManyRequests)]
    [TestCase(HttpStatusCode.OK)]
    public async Task GetAssetAsync_ExhaustedLimit_PausesConcurrentRequestsOnlyForSameService(HttpStatusCode status)
    {
        // Arrange
        var clock = new FakeTimeProvider();
        var calls = 0;
        using var handler = new TInvestTestHandler((_, _) =>
        {
            if (Interlocked.Increment(ref calls) != 1)
            {
                return Json("{}");
            }

            var response = Json("{}");
            response.StatusCode = status;
            response.Headers.Add("x-ratelimit-remaining", "0");
            response.Headers.Add("x-ratelimit-reset", "9");
            return response;
        });
        var client = handler.CreateClient(clock);

        // Act
        var asset = client.GetAssetAsync("asset");
        var bonds = new Task<BondDto?>[16];
        Parallel.For(0, bonds.Length, i => bonds[i] = client.GetBondAsync(i.ToString()));
        var portfolio = client.GetPortfolioAsync("account");
        var methodsBeforeReset = handler.Requests.Select(request => request.Method).ToArray();
        clock.Advance(TimeSpan.FromSeconds(10));
        await Task.WhenAll([asset, portfolio, .. bonds]).WaitAsync(TimeSpan.FromSeconds(5));

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(methodsBeforeReset, Is.EqualTo(new[] { "GetAssetBy", "GetPortfolio" }));
            Assert.That(handler.Requests.Count(request => request.Method == "BondBy"), Is.EqualTo(bonds.Length));
            Assert.That(handler.Requests.Count(request => request.Method == "GetAssetBy"),
                Is.EqualTo(status == HttpStatusCode.OK ? 1 : 2));
        });
    }

    private static HttpResponseMessage RateLimited(int seconds)
    {
        return new HttpResponseMessage(HttpStatusCode.TooManyRequests)
        {
            Headers = { RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(seconds)) }
        };
    }
}
