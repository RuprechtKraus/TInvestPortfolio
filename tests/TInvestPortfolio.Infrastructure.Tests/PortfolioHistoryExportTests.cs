using ClosedXML.Excel;
using NUnit.Framework;
using TInvestPortfolio.Core.Models;
using TInvestPortfolio.Core.Services;
using TInvestPortfolio.Infrastructure.Excel;
using TInvestPortfolio.Infrastructure.TInvest;
using static TInvestPortfolio.Infrastructure.Tests.TInvestTestHandler;

namespace TInvestPortfolio.Infrastructure.Tests;

[TestFixture]
public sealed class PortfolioHistoryExportTests
{
    private const string FirstPage = """
        {
          "hasNext": true, "nextCursor": "older", "items": [
            {
              "id": "sell", "type": "OPERATION_TYPE_SELL", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "current-bond", "date": "2025-01-03T08:00:00Z",
              "brokerAccountId": "selected", "quantity": "10", "quantityDone": "4", "price": {"units": "190", "currency": "rub"}
            },
            {
              "id": "coupon1", "type": "OPERATION_TYPE_COUPON", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "current-bond", "payment": {"units": "20", "nano": 500000000, "currency": "rub"}
            }
          ]
        }
        """;

    private const string SecondPage = """
        {
          "hasNext": false, "items": [
            {
              "id": "coupon1", "type": "OPERATION_TYPE_COUPON", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "current-bond", "payment": {"units": "20", "nano": 500000000, "currency": "rub"}
            },
            {
              "id": "old-coupon", "type": "OPERATION_TYPE_COUPON", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "old-bond", "payment": {"units": "30", "currency": "rub"}
            },
            {
              "id": "repayment", "type": "OPERATION_TYPE_BOND_REPAYMENT_FULL", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "old-bond", "payment": {"units": "800", "currency": "rub"}
            },
            {
              "id": "amortization", "type": "OPERATION_TYPE_BOND_REPAYMENT", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "current-bond", "payment": {"units": "200", "currency": "rub"}
            },
            {
              "id": "buy", "type": "OPERATION_TYPE_BUY", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "current-bond", "brokerAccountId": "other", "quantity": "100", "date": "2022-01-01T10:00:00Z"
            },
            {
              "id": "other-issue", "type": "OPERATION_TYPE_SELL", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "old-bond", "assetUid": "company", "quantity": "9", "date": "2023-01-01T10:00:00Z"
            },
            {
              "id": "other-coupon", "type": "OPERATION_TYPE_COUPON", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "current-bond", "brokerAccountId": "other", "payment": {"units": "912", "currency": "rub"}
            },
            {
              "id": "buy", "type": "OPERATION_TYPE_BUY", "state": "OPERATION_STATE_EXECUTED",
              "instrumentUid": "current-bond", "date": "2025-01-01T04:05:06Z", "quantity": "10",
              "price": {"units": "130", "currency": "rub"},
              "tradesInfo": {"trades": [
                {"date": "2025-01-02T08:00:00Z", "quantity": "3", "price": {"units": "140", "currency": "rub"}},
                {"date": "2025-01-01T22:05:06Z", "quantity": "7",
                 "price": {"units": "123", "nano": 456789000, "currency": "rub"}}
              ]}
            }
          ]
        }
        """;

    [Test]
    public async Task ExportAsync_PartiallySoldBond_ExportsOnlySelectedAccountAndCurrentIssue()
    {
        // Arrange
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        using var handler = new TInvestTestHandler((method, body) => method switch
        {
            "GetPortfolio" => Json("""
                {"positions":[{"instrumentUid":"current-bond", "quantity":{"units":"6"},
                  "currentPrice":{"units":"150","currency":"rub"}}]}
                """),
            "GetOperationsByCursor" => Json(body.TryGetProperty("cursor", out _) ? SecondPage : FirstPage),
            "GetInstrumentBy" when body.GetProperty("id").GetString() == "current-bond" => Json("""
                {"instrument":{"ticker":"AAA","name":"Bond","isin":"TEST123","assetUid":"company","instrumentType":"bond"}}
                """),
            "BondBy" => Json("""{"instrument":{"amortizationFlag":true}}"""),
            "GetAssetBy" => Json("""{"asset":{"brand":{"company":"Issuer A","sector":"finance"}}}"""),
            _ => throw new InvalidOperationException(method)
        });
        var provider = new TInvestPortfolioProvider(handler.CreateClient());
        var service = new PortfolioExportService(provider, new ExcelPortfolioExporter(), new IssuerAggregator());

        try
        {
            // Act
            await service.ExportAsync(new InvestmentAccount("selected", "Account"), path);

            // Assert
            using var workbook = new XLWorkbook(path);
            var positions = workbook.Worksheet("Портфель");
            var issuers = workbook.Worksheet("По эмитентам");
            var trades = workbook.Worksheet("Сделки");
            var pages = handler.Requests.Where(request => request.Method == "GetOperationsByCursor")
                .Select(request => request.Body).ToArray();
            Assert.Multiple(() =>
            {
                Assert.That(pages, Has.Length.EqualTo(2));
                Assert.That(pages.All(page => page.GetProperty("accountId").GetString() == "selected"), Is.True);
                Assert.That(pages.All(page => page.GetProperty("instrumentId").GetString() == "current-bond"), Is.True);
                Assert.That(pages[0].GetProperty("state").GetString(), Is.EqualTo("OPERATION_STATE_EXECUTED"));
                Assert.That(pages[0].GetProperty("withoutTrades").GetBoolean(), Is.False);
                Assert.That(pages[0].GetProperty("operationTypes").EnumerateArray().Select(type => type.GetString()),
                    Is.SupersetOf(new[] { "OPERATION_TYPE_DIVIDEND", "OPERATION_TYPE_COUPON",
                        "OPERATION_TYPE_BOND_REPAYMENT_FULL", "OPERATION_TYPE_BUY", "OPERATION_TYPE_SELL" }));
                Assert.That(pages[0].TryGetProperty("from", out _), Is.False);
                Assert.That(pages[1].GetProperty("cursor").GetString(), Is.EqualTo("older"));
                Assert.That(handler.Requests.Count(request => request.Method == "GetInstrumentBy"), Is.EqualTo(1));
                Assert.That(handler.Requests.Count(request => request.Method == "GetAssetBy"), Is.EqualTo(1));
                Assert.That(positions.RowsUsed().Count(), Is.EqualTo(2));
                Assert.That(positions.Cell("G2").GetDouble(), Is.EqualTo(6));
                Assert.That(issuers.RowsUsed().Count(), Is.EqualTo(2));
                Assert.That(issuers.Cell("A2").GetString(), Is.EqualTo("Issuer A"));
                Assert.That(issuers.Cell("C2").GetDouble(), Is.EqualTo(900));
                Assert.That(issuers.Cell("E2").GetDouble(), Is.EqualTo(1));
                Assert.That(issuers.Cell("F2").GetDouble(), Is.Zero);
                Assert.That(issuers.Cell("G2").GetDouble(), Is.EqualTo(20.5));
                Assert.That(issuers.Cell("H2").GetDouble(), Is.EqualTo(20.5));
                Assert.That(issuers.Cell("I2").GetDouble(), Is.EqualTo(200));
                Assert.That(issuers.Cell("J2").GetDouble(), Is.EqualTo(220.5));
                Assert.That(trades.RowsUsed().Count(), Is.EqualTo(4));
                Assert.That(trades.Cell("A2").GetDateTime(), Is.EqualTo(new DateTime(2025, 1, 2, 1, 5, 6)));
                Assert.That(trades.Cell("B2").GetString(), Is.EqualTo("Issuer A"));
                Assert.That(trades.Cell("C2").GetString(), Is.EqualTo("AAA"));
                Assert.That(trades.Cell("E2").GetString(), Is.EqualTo("TEST123"));
                Assert.That(trades.Cell("F2").GetString(), Is.EqualTo("Покупка"));
                Assert.That(trades.Cell("G2").GetDouble(), Is.EqualTo(7));
                Assert.That(trades.Cell("H2").GetDouble(), Is.EqualTo(123.456789).Within(1e-9));
                Assert.That(trades.Cell("I2").GetString(), Is.EqualTo("RUB"));
                Assert.That(trades.Cell("J2").GetString(), Is.EqualTo("По сделке"));
                Assert.That(trades.Cell("G3").GetDouble(), Is.EqualTo(3));
                Assert.That(trades.Cell("H3").GetDouble(), Is.EqualTo(140));
                Assert.That(trades.Cell("F4").GetString(), Is.EqualTo("Продажа"));
                Assert.That(trades.Cell("G4").GetDouble(), Is.EqualTo(4));
                Assert.That(trades.Cell("H4").GetDouble(), Is.EqualTo(190));
                Assert.That(trades.Cell("J4").GetString(), Is.EqualTo("По заявке"));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public async Task ExportAsync_EmptyAccount_CreatesAllSheetsWithHeaders()
    {
        // Arrange
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid()}.xlsx");
        var snapshot = new PortfolioSnapshot([], [], []);
        var exporter = new ExcelPortfolioExporter();

        try
        {
            // Act
            await exporter.ExportAsync(snapshot, path);

            // Assert
            using var workbook = new XLWorkbook(path);
            Assert.Multiple(() =>
            {
                Assert.That(workbook.Worksheets.Count, Is.EqualTo(3));
                Assert.That(workbook.Worksheet("По эмитентам").Cell("J1").GetString(), Is.EqualTo("Выплачено за всё время"));
                Assert.That(workbook.Worksheet("Сделки").RowsUsed().Count(), Is.EqualTo(1));
                Assert.That(workbook.Worksheet("Сделки").Cell("H1").GetString(), Is.EqualTo("Цена за единицу"));
            });
        }
        finally
        {
            File.Delete(path);
        }
    }
}
