using ClosedXML.Excel;
using TInvestPortfolio.Core.Abstractions;
using TInvestPortfolio.Core.Models;

namespace TInvestPortfolio.Infrastructure.Excel;

/// <summary>
/// Сохраняет снимок портфеля в Excel-файл формата XLSX.
/// </summary>
public sealed class ExcelPortfolioExporter : IPortfolioExporter
{
    /// <summary>
    /// Создаёт Excel-отчёт с позициями, сводкой выплат по эмитентам и историей сделок.
    /// </summary>
    /// <param name="snapshot">Снимок портфеля для экспорта.</param>
    /// <param name="path">Путь к создаваемому XLSX-файлу.</param>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Задача, завершающаяся после сохранения файла.</returns>
    public Task ExportAsync(PortfolioSnapshot snapshot, string path, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);

        using var workbook = new XLWorkbook();
        CreatePortfolioSheet(workbook, snapshot);
        CreateIssuerSheet(workbook, snapshot);
        CreateTradesSheet(workbook, snapshot, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        workbook.SaveAs(path);

        return Task.CompletedTask;
    }

    private static void CreatePortfolioSheet(XLWorkbook workbook, PortfolioSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("Портфель");
        var headers = new[]
        {
            "Счёт", "Эмитент", "Тикер", "Инструмент", "ISIN", "Тип", "Количество",
            "Средняя цена", "Текущая цена", "Стоимость", "Доход/убыток", "НКД", "Валюта",
            "Номинал", "Погашение", "Оферта", "Плавающий купон", "Амортизация", "Суборд.", "Риск"
        };
        WriteHeader(sheet, headers);

        var row = 2;
        foreach (var position in snapshot.Positions)
        {
            sheet.Cell(row, 1).Value = position.AccountName;
            sheet.Cell(row, 2).Value = position.Issuer;
            sheet.Cell(row, 3).Value = position.Ticker;
            sheet.Cell(row, 4).Value = position.Name;
            sheet.Cell(row, 5).Value = position.Isin;
            sheet.Cell(row, 6).Value = position.InstrumentType;
            sheet.Cell(row, 7).Value = position.Quantity;
            sheet.Cell(row, 8).Value = position.AveragePrice;
            sheet.Cell(row, 9).Value = position.CurrentPrice;
            sheet.Cell(row, 10).Value = position.MarketValue;
            sheet.Cell(row, 11).Value = position.ExpectedYield;
            sheet.Cell(row, 12).Value = position.CurrentNkd;
            sheet.Cell(row, 13).Value = position.Currency.ToUpperInvariant();
            sheet.Cell(row, 14).Value = position.Bond?.Nominal;
            sheet.Cell(row, 15).Value = position.Bond?.MaturityDate?.ToString("yyyy-MM-dd") ?? string.Empty;
            sheet.Cell(row, 16).Value = position.Bond?.OfferDate?.ToString("yyyy-MM-dd") ?? string.Empty;
            sheet.Cell(row, 17).Value = position.Bond is null ? string.Empty : ToYesNo(position.Bond.FloatingCoupon);
            sheet.Cell(row, 18).Value = position.Bond is null ? string.Empty : ToYesNo(position.Bond.Amortizing);
            sheet.Cell(row, 19).Value = position.Bond is null ? string.Empty : ToYesNo(position.Bond.Subordinated);
            sheet.Cell(row, 20).Value = FormatRiskLevel(position.Bond?.RiskLevel);
            row++;
        }

        FormatTable(sheet, row - 1, headers.Length, [7, 8, 9, 10, 11, 12, 14]);
    }

    private static void CreateIssuerSheet(XLWorkbook workbook, PortfolioSnapshot snapshot)
    {
        var sheet = workbook.Worksheets.Add("По эмитентам");
        var headers = new[]
        {
            "Эмитент", "Сектор", "Стоимость", "Валюта", "Доля", "Дивиденды", "Купоны",
            "Дивиденды и купоны", "Погашение облигаций", "Выплачено за всё время"
        };
        WriteHeader(sheet, headers);

        var row = 2;
        foreach (var issuer in snapshot.Issuers)
        {
            sheet.Cell(row, 1).Value = issuer.Issuer;
            sheet.Cell(row, 2).Value = issuer.Sector;
            sheet.Cell(row, 3).Value = issuer.MarketValue;
            sheet.Cell(row, 4).Value = issuer.Currency;
            sheet.Cell(row, 5).Value = issuer.Share;
            sheet.Cell(row, 6).Value = issuer.Dividends;
            sheet.Cell(row, 7).Value = issuer.Coupons;
            sheet.Cell(row, 8).Value = issuer.Income;
            sheet.Cell(row, 9).Value = issuer.BondRepayments;
            sheet.Cell(row, 10).Value = issuer.TotalPaid;
            row++;
        }

        FormatTable(sheet, row - 1, headers.Length, [3, 6, 7, 8, 9, 10]);
        sheet.Column(5).Style.NumberFormat.Format = "0.00%";
    }

    private static void CreateTradesSheet(XLWorkbook workbook, PortfolioSnapshot snapshot, CancellationToken cancellationToken)
    {
        var sheet = workbook.Worksheets.Add("Сделки");
        var headers = new[]
        {
            "Дата и время (МСК)", "Эмитент", "Тикер", "Инструмент", "ISIN", "Операция",
            "Количество, шт.", "Цена за единицу", "Валюта", "Источник"
        };
        WriteHeader(sheet, headers);

        var moscow = TimeZoneInfo.FindSystemTimeZoneById("Russian Standard Time");
        var row = 2;
        foreach (var trade in snapshot.Trades)
        {
            cancellationToken.ThrowIfCancellationRequested();
            sheet.Cell(row, 1).Value = TimeZoneInfo.ConvertTime(trade.Date, moscow).DateTime;
            sheet.Cell(row, 2).Value = trade.Issuer;
            sheet.Cell(row, 3).Value = trade.Ticker;
            sheet.Cell(row, 4).Value = trade.Name;
            sheet.Cell(row, 5).Value = trade.Isin;
            sheet.Cell(row, 6).Value = trade.Side == TradeSide.Buy ? "Покупка" : "Продажа";
            sheet.Cell(row, 7).Value = trade.Quantity;
            sheet.Cell(row, 8).Value = trade.Price;
            sheet.Cell(row, 9).Value = trade.Currency.ToUpperInvariant();
            sheet.Cell(row, 10).Value = trade.IsOrderSummary ? "По заявке" : "По сделке";
            row++;
        }

        sheet.Column(1).Style.NumberFormat.Format = "dd.mm.yyyy hh:mm:ss";
        sheet.Column(7).Style.NumberFormat.Format = "#,##0";
        sheet.Column(8).Style.NumberFormat.Format = "#,##0.00#######";
        FormatTable(sheet, row - 1, headers.Length, []);
    }

    private static void WriteHeader(IXLWorksheet sheet, IReadOnlyList<string> headers)
    {
        for (var column = 1; column <= headers.Count; column++)
        {
            sheet.Cell(1, column).Value = headers[column - 1];
        }

        sheet.Row(1).Style.Font.Bold = true;
        sheet.Row(1).Style.Fill.BackgroundColor = XLColor.FromHtml("1F4E78");
        sheet.Row(1).Style.Font.FontColor = XLColor.White;
        sheet.SheetView.FreezeRows(1);
    }

    private static void FormatTable(
        IXLWorksheet sheet,
        int lastRow,
        int columns,
        IReadOnlyCollection<int> numericColumns)
    {
        if (lastRow >= 2)
        {
            sheet.Range(1, 1, lastRow, columns).CreateTable();
            foreach (var column in numericColumns)
            {
                sheet.Column(column).Style.NumberFormat.Format = "#,##0.00";
            }
        }

        sheet.Columns().AdjustToContents();
    }

    private static string ToYesNo(bool value)
    {
        return value ? "Да" : "Нет";
    }

    private static string FormatRiskLevel(string? riskLevel)
    {
        return riskLevel switch
        {
            "RISK_LEVEL_LOW" => "Низкий",
            "RISK_LEVEL_MODERATE" => "Средний",
            "RISK_LEVEL_HIGH" => "Высокий",
            "RISK_LEVEL_UNSPECIFIED" or null or "" => "Не указан",
            _ => riskLevel
        };
    }
}
