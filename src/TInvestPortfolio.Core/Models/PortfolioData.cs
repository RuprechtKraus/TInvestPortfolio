namespace TInvestPortfolio.Core.Models;

/// <summary>
/// Текущие позиции одного счёта и все доступные выплаты и сделки по этим инструментам на этом счёте.
/// </summary>
public sealed record PortfolioData(
    IReadOnlyList<PortfolioPosition> Positions,
    IReadOnlyList<IssuerPayment> Payments,
    IReadOnlyList<PortfolioTrade> Trades);

/// <summary>
/// Выплата по инструменту в валюте зачисления.
/// </summary>
public sealed record IssuerPayment(
    string Issuer,
    string Sector,
    string Currency,
    PaymentType Type,
    decimal Amount);

public enum PaymentType
{
    Dividend,
    Coupon,
    BondRepayment
}

/// <summary>
/// Исполненная сделка с количеством в единицах инструмента и ценой за единицу.
/// </summary>
public sealed record PortfolioTrade(
    DateTimeOffset Date,
    string Issuer,
    string Ticker,
    string Name,
    string? Isin,
    TradeSide Side,
    long Quantity,
    decimal? Price,
    string Currency,
    bool IsOrderSummary);

public enum TradeSide
{
    Buy,
    Sell
}
