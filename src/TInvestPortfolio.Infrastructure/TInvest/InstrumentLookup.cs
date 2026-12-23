using System.Collections.Concurrent;
using System.Net;
using TInvestPortfolio.Infrastructure.TInvest.Models;

namespace TInvestPortfolio.Infrastructure.TInvest;

/// <summary>
/// Общий справочник инструментов для позиций и операций одного экспорта.
/// </summary>
internal sealed class InstrumentLookup(ITInvestClient client, CancellationToken cancellationToken)
{
    private readonly ConcurrentDictionary<string, Lazy<Task<InstrumentDto>>> _instruments = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<AssetDto?>>> _assets = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<BondDto?>>> _bonds = new();

    public async Task<InstrumentInfo> GetPositionInstrumentAsync(PortfolioPositionDto position)
    {
        var instrument = await _instruments.GetOrAdd(position.InstrumentUid,
            id => new(() => client.GetInstrumentAsync(id, cancellationToken))).Value;
        var asset = string.IsNullOrWhiteSpace(instrument.AssetUid)
            ? null
            : await _assets.GetOrAdd(instrument.AssetUid, id => new(() => GetAssetAsync(id))).Value;
        var ticker = string.IsNullOrWhiteSpace(instrument.Ticker) ? position.Ticker : instrument.Ticker;
        var issuer = FirstNonEmpty(asset?.Brand?.Company, asset?.Brand?.Name, asset?.Name, instrument.Name) ?? ticker;
        var sector = SectorLocalizer.ToRussian(asset?.Brand?.Sector);

        return new InstrumentInfo(instrument, ticker, issuer, sector);
    }

    public Task<BondDto?> GetBondAsync(string instrumentUid)
    {
        return _bonds.GetOrAdd(instrumentUid, id => new(() => client.GetBondAsync(id, cancellationToken))).Value;
    }

    private async Task<AssetDto?> GetAssetAsync(string assetUid)
    {
        try
        {
            return await client.GetAssetAsync(assetUid, cancellationToken);
        }
        catch (HttpRequestException exception) when (exception.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
    }
}

internal sealed record InstrumentInfo(InstrumentDto Instrument, string Ticker, string Issuer, string Sector);
