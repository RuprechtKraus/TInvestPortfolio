namespace TInvestPortfolio.Core.Models;

/// <summary>
/// Стоимость позиций и выплаты одного эмитента в одной валюте за всё время.
/// </summary>
public sealed record IssuerPosition(
    string Issuer,
    string Sector,
    string Currency,
    decimal MarketValue,
    decimal Share,
    decimal Dividends,
    decimal Coupons,
    decimal BondRepayments)
{
    public decimal Income => Dividends + Coupons;
    public decimal TotalPaid => Income + BondRepayments;
}
