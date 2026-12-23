using NUnit.Framework;
using TInvestPortfolio.Core.Models;
using TInvestPortfolio.Core.Services;

namespace TInvestPortfolio.Core.Tests;

[TestFixture]
public sealed class IssuerAggregatorTests
{
    private readonly IssuerAggregator _aggregator = new IssuerAggregator();

    [Test]
    public void CreateSnapshot_MultiplePositionsForSameIssuer_AggregatesMarketValueAndShare()
    {
        // Arrange
        PortfolioPosition[] positions =
        [
            Position("Issuer A", "RUB", 100m),
            Position("Issuer A", "RUB", 50m),
            Position("Issuer B", "RUB", 50m)
        ];

        // Act
        var snapshot = _aggregator.CreateSnapshot(positions);

        // Assert
        Assert.That(snapshot.Issuers, Has.Count.EqualTo(2));
        var issuerA = snapshot.Issuers.Single(item => item.Issuer == "Issuer A");
        Assert.Multiple(() =>
        {
            Assert.That(issuerA.MarketValue, Is.EqualTo(150m));
            Assert.That(issuerA.Share, Is.EqualTo(0.75m));
        });
    }

    [Test]
    public void CreateSnapshot_PositionsInDifferentCurrencies_CalculatesSharesPerCurrency()
    {
        // Arrange
        PortfolioPosition[] positions =
        [
            Position("Issuer A", "RUB", 100m),
            Position("Issuer B", "RUB", 100m),
            Position("Issuer A", "USD", 20m)
        ];

        // Act
        var snapshot = _aggregator.CreateSnapshot(positions);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(
                snapshot.Issuers.Single(item => item.Issuer == "Issuer A" && item.Currency == "RUB").Share,
                Is.EqualTo(0.5m));
            Assert.That(
                snapshot.Issuers.Single(item => item.Issuer == "Issuer B" && item.Currency == "RUB").Share,
                Is.EqualTo(0.5m));
            Assert.That(
                snapshot.Issuers.Single(item => item.Issuer == "Issuer A" && item.Currency == "USD").Share,
                Is.EqualTo(1m));
        });
    }

    [Test]
    public void CreateSnapshot_PaymentsForSeveralInstruments_SumsOncePerIssuerAndCurrency()
    {
        // Arrange
        var portfolio = new PortfolioData(
            [Position("A", "rub", 200m), Position("A", "RUB", 100m), Position("B", "RUB", 100m)],
            [
                new IssuerPayment("A", "Финансы", "RUB", PaymentType.Dividend, 12.35m),
                new IssuerPayment("A", "Финансы", "rub", PaymentType.Dividend, 4.65m),
                new IssuerPayment("A", "Финансы", "RUB", PaymentType.Coupon, 5m),
                new IssuerPayment("A", "Финансы", "RUB", PaymentType.BondRepayment, 1000m),
                new IssuerPayment("A", "Финансы", "USD", PaymentType.Dividend, 7m)
            ],
            []);

        // Act
        var snapshot = _aggregator.CreateSnapshot(portfolio);

        // Assert
        var rub = snapshot.Issuers.Single(item => item.Issuer == "A" && item.Currency == "RUB");
        var usd = snapshot.Issuers.Single(item => item.Currency == "USD");
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Issuers, Has.Count.EqualTo(3));
            Assert.That(rub.Dividends, Is.EqualTo(17m));
            Assert.That(rub.Coupons, Is.EqualTo(5m));
            Assert.That(rub.Income, Is.EqualTo(22m));
            Assert.That(rub.BondRepayments, Is.EqualTo(1000m));
            Assert.That(rub.TotalPaid, Is.EqualTo(1022m));
            Assert.That(rub.MarketValue, Is.EqualTo(300m));
            Assert.That(rub.Share, Is.EqualTo(0.75m));
            Assert.That(usd.TotalPaid, Is.EqualTo(7m));
            Assert.That(usd.Share, Is.Zero);
            Assert.That(snapshot.Issuers.Single(item => item.Issuer == "B").TotalPaid, Is.Zero);
        });
    }

    [Test]
    public void CreateSnapshot_OnlyClosedPositionWithHistory_ExcludesIssuerAndTrades()
    {
        // Arrange
        var payment = new IssuerPayment("A", "Финансы", "RUB", PaymentType.Coupon, 1.01m);
        var trade = new PortfolioTrade(DateTimeOffset.UnixEpoch, "A", "A", "Bond", null,
            TradeSide.Sell, 10, 100m, "RUB", false);
        var portfolio = new PortfolioData([], [payment], [trade]);

        // Act
        var snapshot = _aggregator.CreateSnapshot(portfolio);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Positions, Is.Empty);
            Assert.That(snapshot.Issuers, Is.Empty);
            Assert.That(snapshot.Trades, Is.Empty);
        });
    }

    [Test]
    public void CreateSnapshot_EmptyPortfolio_ReturnsEmptyPositionsAndIssuers()
    {
        // Arrange
        var positions = Array.Empty<PortfolioPosition>();

        // Act
        var snapshot = _aggregator.CreateSnapshot(positions);

        // Assert
        Assert.Multiple(() =>
        {
            Assert.That(snapshot.Positions, Is.Empty);
            Assert.That(snapshot.Issuers, Is.Empty);
        });
    }

    [Test]
    public void CreateSnapshot_ZeroCurrencyTotal_ReturnsZeroShare()
    {
        // Arrange
        var positions = new[] { Position("Issuer A", "RUB", 0m) };

        // Act
        var snapshot = _aggregator.CreateSnapshot(positions);

        // Assert
        Assert.That(snapshot.Issuers.Single().Share, Is.EqualTo(0m));
    }

    [Test]
    public void CreateSnapshot_MultipleSectorsForIssuer_UsesFirstNonEmptySector()
    {
        // Arrange
        PortfolioPosition[] positions =
        [
            Position("Issuer A", "RUB", 100m, ""),
            Position("Issuer A", "RUB", 50m, "Финансы")
        ];

        // Act
        var snapshot = _aggregator.CreateSnapshot(positions);

        // Assert
        Assert.That(snapshot.Issuers.Single().Sector, Is.EqualTo("Финансы"));
    }

    [Test]
    public void CreateSnapshot_EmptySector_ReturnsNotSpecifiedSector()
    {
        // Arrange
        var positions = new[] { Position("Issuer A", "RUB", 100m, "") };

        // Act
        var snapshot = _aggregator.CreateSnapshot(positions);

        // Assert
        Assert.That(snapshot.Issuers.Single().Sector, Is.EqualTo("Не указан"));
    }

    private static PortfolioPosition Position(string issuer, string currency, decimal marketValue, string sector = "Не указан")
    {
        return new PortfolioPosition(
            "Account",
            "TICKER",
            "Instrument",
            issuer,
            sector,
            "bond",
            null,
            1m,
            marketValue,
            marketValue,
            marketValue,
            0m,
            0m,
            currency,
            null);
    }
}
