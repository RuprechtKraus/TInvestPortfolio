using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NUnit.Framework;
using TInvestPortfolio.Core.Models;
using TInvestPortfolio.Infrastructure.TInvest;
using static TInvestPortfolio.Infrastructure.Tests.TInvestTestHandler;

namespace TInvestPortfolio.Infrastructure.Tests;

[TestFixture]
public sealed class TInvestPortfolioProviderTests
{
    private const string CurrentPortfolio = """
        {"positions":[{"instrumentUid":"active","figi":"FIGI1","quantity":{"units":"2"}}]}
        """;

    private const string Instrument = """
        {"instrument":{"ticker":"AAA","assetUid":"company","name":"Share","instrumentType":"share"}}
        """;

    private static readonly InvestmentAccount Account = new("id", "Account");

    [Test]
    public async Task GetPortfolioAsync_UnrelatedAndUnexecutedOperations_OnlyIncludesActualCreditsAndTrades()
    {
        // Arrange
        const string history = """
            {"items":[
              {"instrumentUid":"active","type":"OPERATION_TYPE_DIV_EXT","state":"OPERATION_STATE_EXECUTED","assetUid":"company",
               "payment":{"units":"15","currency":"usd"}},
              {"instrumentUid":"active","type":"OPERATION_TYPE_COUPON","state":"OPERATION_STATE_CANCELED","payment":{"units":"99"}},
              {"instrumentUid":"active","type":"OPERATION_TYPE_COUPON","state":"OPERATION_STATE_EXECUTED","payment":{"units":"-9"}},
              {"instrumentUid":"active","type":"OPERATION_TYPE_DIVIDEND_TAX","state":"OPERATION_STATE_EXECUTED","payment":{"units":"-1"}},
              {"instrumentUid":"active","type":"OPERATION_TYPE_INPUT","state":"OPERATION_STATE_EXECUTED","payment":{"units":"1000"}},
              {"instrumentUid":"active","type":"OPERATION_TYPE_BUY","state":"OPERATION_STATE_PROGRESS","quantity":"5"},
              {"instrumentUid":"active","type":"OPERATION_TYPE_SELL","state":"OPERATION_STATE_CANCELED","quantity":"3"},
              {"instrumentUid":"active","type":"OPERATION_TYPE_SELL","state":"OPERATION_STATE_EXECUTED","quantity":"3","quantityRest":"3"},
              {"instrumentUid":"active","type":"OPERATION_TYPE_SELL_MARGIN","state":"OPERATION_STATE_EXECUTED","date":"2024-01-01T10:00:00Z",
               "ticker":"OLD","quantity":"10","quantityRest":"2","payment":{"units":"160","currency":"rub"},
               "price":{"units":"20"},"tradesInfo":{"trades":[]}}
            ]}
            """;
        using var handler = CreateHandler(history);
        var provider = new TInvestPortfolioProvider(handler.CreateClient());

        // Act
        var portfolio = await provider.GetPortfolioAsync(Account);

        // Assert
        var payment = portfolio.Payments.Single();
        var trade = portfolio.Trades.Single();
        Assert.Multiple(() =>
        {
            Assert.That(payment, Is.EqualTo(new IssuerPayment("Issuer", "Энергетика", "usd", PaymentType.Dividend, 15m)));
            Assert.That(trade.Ticker, Is.EqualTo("AAA"));
            Assert.That(trade.Quantity, Is.EqualTo(8));
            Assert.That(trade.Side, Is.EqualTo(TradeSide.Sell));
            Assert.That(trade.Currency, Is.EqualTo("rub"));
            Assert.That(trade.Price, Is.EqualTo(20m));
        });
    }

    [Test]
    public async Task GetPortfolioAsync_OnlyEmptyPositions_DoesNotRequestAnyHistory()
    {
        // Arrange
        using var handler = new TInvestTestHandler((method, _) => method == "GetPortfolio"
            ? Json("""
                {"positions":[{"instrumentUid":"closed","quantity":{"units":"0"}},
                              {"instrumentUid":"empty"},{"quantity":{"units":"1"}}]}
                """)
            : throw new InvalidOperationException(method));
        var provider = new TInvestPortfolioProvider(handler.CreateClient());

        // Act
        var portfolio = await provider.GetPortfolioAsync(Account);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(handler.Requests, Has.Count.EqualTo(1));
            Assert.That(portfolio.Positions, Is.Empty);
            Assert.That(portfolio.Payments, Is.Empty);
            Assert.That(portfolio.Trades, Is.Empty);
        });
    }

    [Test]
    public async Task GetPortfolioAsync_ReopenedPosition_KeepsPriorTradesAndMatchesLegacyFigi()
    {
        // Arrange
        const string history = """
            {"items":[
              {"type":"OPERATION_TYPE_BUY_CARD","state":"OPERATION_STATE_EXECUTED","figi":"FIGI1",
               "date":"2020-01-01T00:00:00Z","quantityDone":"10","price":{"units":"12","currency":"rub"}},
              {"type":"OPERATION_TYPE_SELL","state":"OPERATION_STATE_EXECUTED","instrumentUid":"active",
               "date":"2021-01-01T00:00:00Z","quantityDone":"10","price":{"units":"15","currency":"rub"}},
              {"type":"OPERATION_TYPE_BUY","state":"OPERATION_STATE_EXECUTED","instrumentUid":"active",
               "date":"2022-01-01T00:00:00Z","quantityDone":"2","price":{"units":"14","currency":"rub"}},
              {"type":"OPERATION_TYPE_BUY","state":"OPERATION_STATE_EXECUTED","instrumentUid":"other","figi":"FIGI1",
               "date":"2022-01-01T00:00:00Z","quantityDone":"4"},
              {"type":"OPERATION_TYPE_BUY","state":"OPERATION_STATE_EXECUTED","figi":"OTHER","ticker":"AAA",
               "date":"2022-01-01T00:00:00Z","quantityDone":"5"},
              {"type":"OPERATION_TYPE_DIVIDEND","state":"OPERATION_STATE_EXECUTED","assetUid":"company",
               "payment":{"units":"999","currency":"rub"}}
            ]}
            """;
        using var handler = CreateHandler(history);
        var provider = new TInvestPortfolioProvider(handler.CreateClient());

        // Act
        var portfolio = await provider.GetPortfolioAsync(Account);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(portfolio.Trades.Select(trade => trade.Quantity), Is.EqualTo(new long[] { 10, 10, 2 }));
            Assert.That(portfolio.Trades.Select(trade => trade.Price), Is.EqualTo(new decimal[] { 12, 15, 14 }));
            Assert.That(portfolio.Trades.Select(trade => trade.Side),
                Is.EqualTo(new[] { TradeSide.Buy, TradeSide.Sell, TradeSide.Buy }));
            Assert.That(portfolio.Payments, Is.Empty);
        });
    }

    [Test]
    public async Task GetPortfolioAsync_MultiplePositions_RequestsEachCurrentInstrumentOnce()
    {
        // Arrange
        using var handler = new TInvestTestHandler((method, body) => method switch
        {
            "GetPortfolio" => Json("""
                {"positions":[
                  {"instrumentUid":"one","quantity":{"units":"1"}},
                  {"instrumentUid":"two","quantity":{"units":"3"}},
                  {"instrumentUid":"one","quantity":{"units":"2"}},
                  {"instrumentUid":"old","quantity":{"units":"0"}}
                ]}
                """),
            "GetInstrumentBy" => Json(Instrument),
            "GetAssetBy" => Json("{}"),
            "GetOperationsByCursor" => Json($$$"""
                {"items":[{"instrumentUid":"{{{body.GetProperty("instrumentId").GetString()}}}",
                 "type":"OPERATION_TYPE_DIVIDEND","state":"OPERATION_STATE_EXECUTED",
                 "payment":{"units":"1","currency":"rub"}}]}
                """),
            _ => throw new InvalidOperationException(method)
        });
        var provider = new TInvestPortfolioProvider(handler.CreateClient());

        // Act
        var portfolio = await provider.GetPortfolioAsync(Account);

        // Assert
        var requests = handler.Requests.Where(request => request.Method == "GetOperationsByCursor");
        Assert.Multiple(() =>
        {
            Assert.That(requests.Select(request => request.Body.GetProperty("instrumentId").GetString()),
                Is.EquivalentTo(new[] { "one", "two" }));
            Assert.That(portfolio.Payments.Sum(payment => payment.Amount), Is.EqualTo(2m));
        });
    }

    [Test]
    public async Task GetPortfolioAsync_LargePortfolioHitsServiceLimit_KeepsAllPositionsAndTheirHistoryInOrder()
    {
        // Arrange
        var ids = Enumerable.Range(1, 250).Select(i => $"bond-{i}").ToArray();
        var portfolioJson = JsonSerializer.Serialize(new
        {
            positions = ids.Select(id => new { instrumentUid = id, quantity = new { units = "1" } })
        });
        var clock = new FakeTimeProvider { AutoAdvanceAmount = TimeSpan.FromMinutes(1) };
        var instrumentRequests = 0;
        using var handler = new TInvestTestHandler((method, body) =>
        {
            if (method == "GetPortfolio")
            {
                return Json(portfolioJson);
            }

            if (method == "GetOperationsByCursor")
            {
                return Json($$$"""
                    {"items":[{"instrumentUid":"{{{body.GetProperty("instrumentId").GetString()}}}",
                     "type":"OPERATION_TYPE_COUPON","state":"OPERATION_STATE_EXECUTED","payment":{"units":"1"}}]}
                    """);
            }

            if (Interlocked.Increment(ref instrumentRequests) is 201 or 401 or 601)
            {
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }

            var id = body.GetProperty("id").GetString();
            return method switch
            {
                "GetInstrumentBy" => Json($$$"""{"instrument":{"assetUid":"{{{id}}}","instrumentType":"bond"}}"""),
                "GetAssetBy" => Json($$$"""{"asset":{"name":"{{{id}}}"}}"""),
                "BondBy" => Json("{}"),
                _ => throw new InvalidOperationException(method)
            };
        });
        var provider = new TInvestPortfolioProvider(handler.CreateClient(clock));

        // Act
        var portfolio = await provider.GetPortfolioAsync(Account).WaitAsync(TimeSpan.FromSeconds(10));

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(instrumentRequests, Is.EqualTo(ids.Length * 3 + 3));
            Assert.That(portfolio.Positions.Select(position => position.Issuer), Is.EqualTo(ids));
            Assert.That(portfolio.Payments.Select(payment => payment.Issuer), Is.EqualTo(ids));
        });
    }

    [Test]
    public async Task GetPortfolioAsync_FillWithoutPrice_DoesNotSubstituteOrderAverage()
    {
        // Arrange
        const string history = """
            {"items":[
              {"instrumentUid":"active","type":"OPERATION_TYPE_BUY","state":"OPERATION_STATE_EXECUTED","ticker":"AAA",
               "date":"2025-01-01T10:00:00Z","price":{"currency":"rub","units":"100"},
               "tradesInfo":{"trades":[
                 {"quantity":"1","price":{"currency":"rub","units":"90"}},
                 {"quantity":"1"}
               ]}}
            ]}
            """;
        using var handler = CreateHandler(history);
        var provider = new TInvestPortfolioProvider(handler.CreateClient());

        // Act
        var portfolio = await provider.GetPortfolioAsync(Account);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(portfolio.Trades, Has.Count.EqualTo(2));
            Assert.That(portfolio.Trades[0].Price, Is.EqualTo(90m));
            Assert.That(portfolio.Trades[1].Price, Is.Null);
            Assert.That(portfolio.Trades[1].Currency, Is.EqualTo("rub"));
        });
    }

    [Test]
    public async Task GetPortfolioAsync_ConcurrentAccountsWithSameOperationId_KeepsHistorySeparate()
    {
        // Arrange
        using var handler = new TInvestTestHandler((method, body) => method switch
        {
            "GetPortfolio" => Json(CurrentPortfolio),
            "GetInstrumentBy" => Json(Instrument),
            "GetAssetBy" => Json("{}"),
            "GetOperationsByCursor" => Json($$$"""
                {"items":[{"id":"shared","instrumentUid":"active","type":"OPERATION_TYPE_DIVIDEND","state":"OPERATION_STATE_EXECUTED",
                 "ticker":"AAA","payment":{"units":"{{{body.GetProperty("accountId").GetString()}}}","currency":"rub"}}]}
                """),
            _ => throw new InvalidOperationException(method)
        });
        var provider = new TInvestPortfolioProvider(handler.CreateClient());
        var accounts = Enumerable.Range(1, 16).Select(index => new InvestmentAccount(index.ToString(), "Account"));

        // Act
        var portfolios = await Task.WhenAll(accounts.Select(account =>
            Task.Run(() => provider.GetPortfolioAsync(account))));

        // Assert
        Assert.That(portfolios.Select(portfolio => portfolio.Payments.Single().Amount),
            Is.EqualTo(Enumerable.Range(1, 16).Select(index => (decimal)index)));
    }

    private static TInvestTestHandler CreateHandler(string history)
    {
        return new TInvestTestHandler((method, _) => method switch
        {
            "GetPortfolio" => Json(CurrentPortfolio),
            "GetInstrumentBy" => Json(Instrument),
            "GetAssetBy" => Json("""{"asset":{"brand":{"company":"","name":"Issuer","sector":"energy"}}}"""),
            "GetOperationsByCursor" => Json(history),
            _ => throw new InvalidOperationException(method)
        });
    }
}
