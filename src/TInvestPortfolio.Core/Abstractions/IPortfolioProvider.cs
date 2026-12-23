using TInvestPortfolio.Core.Models;

namespace TInvestPortfolio.Core.Abstractions;

/// <summary>
/// Предоставляет данные инвестиционных счетов, их позиций и операций.
/// </summary>
public interface IPortfolioProvider
{
    /// <summary>
    /// Возвращает открытые инвестиционные счета.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список открытых инвестиционных счетов.</returns>
    Task<IReadOnlyList<InvestmentAccount>> GetAccountsAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Возвращает текущие позиции и историю выплат и сделок по ним только на выбранном счёте.
    /// </summary>
    /// <param name="account">Счёт, данные которого необходимо получить.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Позиции, выплаты и сделки выбранного счёта.</returns>
    Task<PortfolioData> GetPortfolioAsync(
        InvestmentAccount account,
        CancellationToken cancellationToken = default);
}
