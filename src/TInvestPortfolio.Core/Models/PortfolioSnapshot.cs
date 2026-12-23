namespace TInvestPortfolio.Core.Models;

/// <summary>
/// Снимок портфеля со сводкой по эмитентам и историей сделок.
/// </summary>
public sealed record PortfolioSnapshot(
    IReadOnlyList<PortfolioPosition> Positions,
    IReadOnlyList<IssuerPosition> Issuers,
    IReadOnlyList<PortfolioTrade> Trades);
