using TInvestPortfolio.Core.Abstractions;
using TInvestPortfolio.Core.Models;

namespace TInvestPortfolio.Core.Services;

/// <summary>
/// Получает позиции и историю выбранного счёта и передаёт снимок портфеля экспортёру.
/// </summary>
public sealed class PortfolioExportService(
    IPortfolioProvider portfolioProvider,
    IPortfolioExporter exporter,
    IssuerAggregator issuerAggregator)
{
    /// <summary>
    /// Экспортирует портфель, выплаты и сделки указанного инвестиционного счёта в файл.
    /// </summary>
    /// <param name="account">Счёт, позиции которого необходимо экспортировать.</param>
    /// <param name="path">Путь к создаваемому файлу экспорта.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Сформированный снимок портфеля.</returns>
    public async Task<PortfolioSnapshot> ExportAsync(
        InvestmentAccount account,
        string path,
        CancellationToken cancellationToken = default)
    {
        var portfolio = await portfolioProvider.GetPortfolioAsync(account, cancellationToken);
        var snapshot = issuerAggregator.CreateSnapshot(portfolio);
        await exporter.ExportAsync(snapshot, path, cancellationToken);

        return snapshot;
    }
}
