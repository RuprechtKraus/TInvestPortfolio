using TInvestPortfolio.Core.Abstractions;
using TInvestPortfolio.Core.Models;
using TInvestPortfolio.Infrastructure.TInvest.Models;

namespace TInvestPortfolio.Infrastructure.TInvest;

/// <summary>
/// Загружает данные T-Invest и преобразует их в модели портфеля приложения.
/// </summary>
public sealed class TInvestPortfolioProvider(ITInvestClient client) : IPortfolioProvider
{
    private const int MaxConcurrentPositions = 4;

    private static readonly Dictionary<string, PaymentType> PaymentTypes = new()
    {
        ["OPERATION_TYPE_DIVIDEND"] = PaymentType.Dividend,
        ["OPERATION_TYPE_DIV_EXT"] = PaymentType.Dividend,
        ["OPERATION_TYPE_COUPON"] = PaymentType.Coupon,
        ["OPERATION_TYPE_BOND_REPAYMENT"] = PaymentType.BondRepayment,
        ["OPERATION_TYPE_BOND_REPAYMENT_FULL"] = PaymentType.BondRepayment
    };

    private static readonly Dictionary<string, TradeSide> TradeSides = new()
    {
        ["OPERATION_TYPE_BUY"] = TradeSide.Buy,
        ["OPERATION_TYPE_BUY_CARD"] = TradeSide.Buy,
        ["OPERATION_TYPE_BUY_MARGIN"] = TradeSide.Buy,
        ["OPERATION_TYPE_DELIVERY_BUY"] = TradeSide.Buy,
        ["OPERATION_TYPE_SELL"] = TradeSide.Sell,
        ["OPERATION_TYPE_SELL_CARD"] = TradeSide.Sell,
        ["OPERATION_TYPE_SELL_MARGIN"] = TradeSide.Sell,
        ["OPERATION_TYPE_DELIVERY_SELL"] = TradeSide.Sell
    };

    /// <summary>
    /// Получает открытые инвестиционные счета пользователя.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены операции.</param>
    /// <returns>Список открытых инвестиционных счетов.</returns>
    public async Task<IReadOnlyList<InvestmentAccount>> GetAccountsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<AccountDto> accounts = await client.GetOpenAccountsAsync(cancellationToken);

        return accounts
            .Select(account => new InvestmentAccount(account.Id, account.Name))
            .ToList();
    }

    /// <inheritdoc />
    public async Task<PortfolioData> GetPortfolioAsync(
        InvestmentAccount account,
        CancellationToken cancellationToken = default)
    {
        var positions = await client.GetPortfolioAsync(account.Id, cancellationToken);
        var lookup = new InstrumentLookup(client, cancellationToken);
        var current = positions
            .Where(position => !string.IsNullOrWhiteSpace(position.InstrumentUid) &&
                               (position.Quantity?.ToDecimal() ?? 0m) != 0m)
            .ToArray();

        // Заполняем массив по индексу, чтобы при параллельной загрузке сохранить порядок позиций для Zip.
        var holdings = new PortfolioPosition[current.Length];
        var parallelOptions = new ParallelOptions
        {
            MaxDegreeOfParallelism = MaxConcurrentPositions,
            CancellationToken = cancellationToken
        };
        await Parallel.ForEachAsync(Enumerable.Range(0, current.Length), parallelOptions, async (index, _) =>
        {
            holdings[index] = await MapPositionAsync(account, current[index], lookup);
        });

        var payments = new List<IssuerPayment>();
        var trades = new List<PortfolioTrade>();
        var types = PaymentTypes.Keys.Concat(TradeSides.Keys).ToArray();
        var instruments = current.Zip(holdings)
            .DistinctBy(pair => pair.First.InstrumentUid, StringComparer.OrdinalIgnoreCase);
        foreach (var (position, holding) in instruments)
        {
            await foreach (var operation in client.GetOperationsAsync(account.Id, position, types, cancellationToken))
            {
                if (PaymentTypes.TryGetValue(operation.Type, out var paymentType))
                {
                    var payment = MapPayment(operation, holding, paymentType);
                    if (payment is not null)
                    {
                        payments.Add(payment);
                    }
                }
                else if (TradeSides.TryGetValue(operation.Type, out var side))
                {
                    trades.AddRange(MapTrades(operation, holding, side));
                }
            }
        }

        return new PortfolioData(holdings, payments, trades);
    }

    private static async Task<PortfolioPosition> MapPositionAsync(
        InvestmentAccount account,
        PortfolioPositionDto position,
        InstrumentLookup lookup)
    {
        var info = await lookup.GetPositionInstrumentAsync(position);
        var instrument = info.Instrument;
        var bond = string.Equals(instrument.InstrumentType, "bond", StringComparison.OrdinalIgnoreCase)
            ? await lookup.GetBondAsync(position.InstrumentUid)
            : null;

        var quantity = position.Quantity?.ToDecimal() ?? 0m;
        var currentPrice = position.CurrentPrice?.ToDecimal() ?? 0m;

        return new PortfolioPosition(
            account.Name,
            info.Ticker,
            instrument.Name,
            info.Issuer,
            info.Sector,
            instrument.InstrumentType,
            instrument.Isin,
            quantity,
            position.AveragePositionPrice?.ToDecimal() ?? 0m,
            currentPrice,
            quantity * currentPrice,
            position.ExpectedYield?.ToDecimal() ?? 0m,
            position.CurrentNkd?.ToDecimal() ?? 0m,
            position.CurrentPrice?.Currency ?? instrument.Currency,
            bond is null
                ? null
                : new BondDetails(
                    bond.Nominal?.ToDecimal(),
                    bond.MaturityDate is null ? null : DateOnly.FromDateTime(bond.MaturityDate.Value.DateTime),
                    bond.OfferDate is null ? null : DateOnly.FromDateTime(bond.OfferDate.Value.DateTime),
                    bond.FloatingCouponFlag,
                    bond.AmortizationFlag,
                    bond.SubordinatedFlag,
                    bond.RiskLevel));
    }

    private static IssuerPayment? MapPayment(OperationDto operation, PortfolioPosition position, PaymentType type)
    {
        var amount = operation.Payment?.ToDecimal() ?? 0m;
        if (amount <= 0m)
        {
            return null;
        }

        var currency = operation.Payment?.Currency;
        return new IssuerPayment(
            position.Issuer,
            position.Sector,
            string.IsNullOrWhiteSpace(currency) ? position.Currency : currency,
            type,
            amount);
    }

    private static IEnumerable<PortfolioTrade> MapTrades(
        OperationDto operation,
        PortfolioPosition position,
        TradeSide side)
    {
        if (operation.TradesInfo?.Trades is { } trades && trades.Any(trade => trade.Quantity > 0))
        {
            foreach (var trade in trades.Where(trade => trade.Quantity > 0))
            {
                yield return MapTrade(operation, position, side, trade.Quantity, trade);
            }

            yield break;
        }

        // Без детализации учитываем только исполненную часть поручения.
        var quantity = operation.QuantityDone > 0 ? operation.QuantityDone : operation.Quantity - operation.QuantityRest;
        if (quantity > 0)
        {
            yield return MapTrade(operation, position, side, quantity, null);
        }
    }

    private static PortfolioTrade MapTrade(
        OperationDto operation,
        PortfolioPosition position,
        TradeSide side,
        long quantity,
        OperationTradeDto? trade)
    {
        // Цена поручения может отличаться от цены каждого из его исполнений.
        var price = trade is null ? operation.Price : trade.Price;
        var currency = string.IsNullOrWhiteSpace(price?.Currency) ? operation.Price?.Currency : price.Currency;
        if (string.IsNullOrWhiteSpace(currency))
        {
            currency = operation.Payment?.Currency;
        }

        var date = trade?.Date ?? operation.Date ??
                   throw new InvalidOperationException($"T-Invest returned a trade without a date for {position.Ticker}.");

        return new PortfolioTrade(
            date,
            position.Issuer,
            position.Ticker,
            position.Name,
            position.Isin,
            side,
            quantity,
            price?.ToDecimal(),
            string.IsNullOrWhiteSpace(currency) ? position.Currency : currency,
            trade is null);
    }
}
