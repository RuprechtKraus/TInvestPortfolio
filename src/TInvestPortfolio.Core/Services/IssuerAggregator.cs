using TInvestPortfolio.Core.Models;

namespace TInvestPortfolio.Core.Services;

/// <summary>
/// Формирует снимок портфеля и агрегирует позиции и выплаты по эмитентам и валютам.
/// </summary>
public sealed class IssuerAggregator
{
    /// <summary>
    /// Создаёт снимок портфеля без истории операций.
    /// </summary>
    public PortfolioSnapshot CreateSnapshot(IEnumerable<PortfolioPosition> positions)
    {
        return CreateSnapshot(new PortfolioData(positions.ToList(), [], []));
    }

    /// <summary>
    /// Рассчитывает доли и выплаты по текущим позициям с разделением по валютам.
    /// </summary>
    public PortfolioSnapshot CreateSnapshot(PortfolioData portfolio)
    {
        var positions = portfolio.Positions
            .OrderBy(position => position.Issuer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(position => position.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var currencyTotals = positions
            .GroupBy(position => position.Currency, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Sum(position => position.MarketValue),
                StringComparer.OrdinalIgnoreCase);
        var holdings = positions.ToLookup(position => (position.Issuer, Currency: position.Currency.ToUpperInvariant()));
        var currentIssuers = holdings.Select(group => group.Key.Issuer).ToHashSet();
        var payments = portfolio.Payments
            .Where(payment => currentIssuers.Contains(payment.Issuer))
            .ToLookup(payment => (payment.Issuer, Currency: payment.Currency.ToUpperInvariant()));

        var keys = holdings.Select(group => group.Key).Union(payments.Select(group => group.Key));
        var issuers = keys
            .Select(key =>
            {
                var issuerPositions = holdings[key];
                var issuerPayments = payments[key];
                var sector = issuerPositions.Select(position => position.Sector)
                    .Concat(issuerPayments.Select(payment => payment.Sector))
                    .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "Не указан";
                var marketValue = issuerPositions.Sum(position => position.MarketValue);
                var currencyTotal = currencyTotals.GetValueOrDefault(key.Currency);

                return new IssuerPosition(
                    key.Issuer,
                    sector,
                    key.Currency,
                    marketValue,
                    currencyTotal == 0m ? 0m : marketValue / currencyTotal,
                    issuerPayments.Where(payment => payment.Type == PaymentType.Dividend).Sum(payment => payment.Amount),
                    issuerPayments.Where(payment => payment.Type == PaymentType.Coupon).Sum(payment => payment.Amount),
                    issuerPayments.Where(payment => payment.Type == PaymentType.BondRepayment).Sum(payment => payment.Amount));
            })
            .OrderByDescending(position => position.MarketValue)
            .ThenBy(position => position.Issuer, StringComparer.OrdinalIgnoreCase)
            .ThenBy(position => position.Currency)
            .ToList();

        var trades = portfolio.Trades
            .Where(trade => currentIssuers.Contains(trade.Issuer))
            .OrderBy(trade => trade.Date)
            .ToList();
        return new PortfolioSnapshot(positions, issuers, trades);
    }
}
