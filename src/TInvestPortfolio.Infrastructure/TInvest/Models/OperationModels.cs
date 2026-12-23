using System.Text.Json.Serialization;
using JetBrains.Annotations;

namespace TInvestPortfolio.Infrastructure.TInvest.Models;

/// <summary>
/// Страница истории операций по счёту.
/// </summary>
[PublicAPI]
public sealed class OperationsPageDto
{
    [JsonPropertyName("items")]
    public List<OperationDto> Items { get; init; } = [];

    [JsonPropertyName("hasNext")]
    public bool HasNext { get; init; }

    [JsonPropertyName("nextCursor")]
    public string? NextCursor { get; init; }
}

/// <summary>
/// Операция T-Invest с суммой выплаты или параметрами торгового поручения.
/// </summary>
[PublicAPI]
public sealed class OperationDto
{
    [JsonPropertyName("brokerAccountId")]
    public string? BrokerAccountId { get; init; }

    [JsonPropertyName("id")]
    public string Id { get; init; } = string.Empty;

    [JsonPropertyName("type")]
    public string Type { get; init; } = string.Empty;

    [JsonPropertyName("state")]
    public string State { get; init; } = string.Empty;

    [JsonPropertyName("date")]
    public DateTimeOffset? Date { get; init; }

    [JsonPropertyName("instrumentUid")]
    public string? InstrumentUid { get; init; }

    [JsonPropertyName("figi")]
    public string? Figi { get; init; }

    [JsonPropertyName("payment")]
    public MoneyValueDto? Payment { get; init; }

    [JsonPropertyName("price")]
    public MoneyValueDto? Price { get; init; }

    [JsonPropertyName("quantity")]
    public long Quantity { get; init; }

    [JsonPropertyName("quantityRest")]
    public long QuantityRest { get; init; }

    [JsonPropertyName("quantityDone")]
    public long QuantityDone { get; init; }

    [JsonPropertyName("tradesInfo")]
    public OperationTradesDto? TradesInfo { get; init; }
}

/// <summary>
/// Исполнения одного поручения.
/// </summary>
[PublicAPI]
public sealed class OperationTradesDto
{
    [JsonPropertyName("trades")]
    public List<OperationTradeDto> Trades { get; init; } = [];
}

/// <summary>
/// Время, количество и цена отдельной сделки.
/// </summary>
[PublicAPI]
public sealed class OperationTradeDto
{
    [JsonPropertyName("date")]
    public DateTimeOffset? Date { get; init; }

    [JsonPropertyName("quantity")]
    public long Quantity { get; init; }

    [JsonPropertyName("price")]
    public MoneyValueDto? Price { get; init; }
}
