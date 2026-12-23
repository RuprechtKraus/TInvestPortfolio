using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TInvestPortfolio.Infrastructure.Configuration;
using TInvestPortfolio.Infrastructure.TInvest.Models;

namespace TInvestPortfolio.Infrastructure.TInvest;

/// <summary>
/// Выполняет HTTP-запросы к REST API T-Invest с общей паузой для методов одного сервиса при исчерпании лимита.
/// </summary>
public sealed class TInvestClient(
    HttpClient httpClient,
    IOptions<TInvestOptions> options,
    TimeProvider? timeProvider = null,
    ILogger<TInvestClient>? logger = null) : ITInvestClient
{
    private const string ApiPrefix = "/rest/tinkoff.public.invest.api.contract.v1.";
    private const int MaxRetries = 3;
    private const int MaxRetryDelaySeconds = 300;

    private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _resumeAt = new();

    private static readonly JsonSerializerOptions _jsonOptions = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    /// <summary>
    /// Получает список открытых счетов T-Invest.
    /// </summary>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Список контрактов открытых счетов.</returns>
    public async Task<IReadOnlyList<AccountDto>> GetOpenAccountsAsync(CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<AccountsResponse>(
            "UsersService/GetAccounts",
            new { status = "ACCOUNT_STATUS_OPEN" },
            cancellationToken);

        return response.Accounts;
    }

    /// <summary>
    /// Получает позиции портфеля указанного счёта.
    /// </summary>
    /// <param name="accountId">Идентификатор инвестиционного счёта T-Invest.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Список контрактов позиций портфеля.</returns>
    public async Task<IReadOnlyList<PortfolioPositionDto>> GetPortfolioAsync(
        string accountId,
        CancellationToken cancellationToken = default)
    {
        var response =
            await PostAsync<PortfolioResponse>("OperationsService/GetPortfolio", new { accountId }, cancellationToken);

        return response.Positions;
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<OperationDto> GetOperationsAsync(
        string accountId,
        PortfolioPositionDto position,
        IReadOnlyCollection<string> operationTypes,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        const string executed = "OPERATION_STATE_EXECUTED";
        var cursors = new HashSet<string>();
        var seenOperations = new HashSet<string>();
        string? cursor = null;
        while (true)
        {
            var page = await PostAsync<OperationsPageDto>(
                "OperationsService/GetOperationsByCursor",
                new
                {
                    accountId,
                    instrumentId = position.InstrumentUid,
                    operationTypes,
                    state = executed,
                    withoutTrades = false,
                    limit = 1000,
                    cursor
                },
                cancellationToken);

            foreach (var operation in page.Items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (operation.State == executed && MatchesPosition(operation, accountId, position) &&
                    (string.IsNullOrEmpty(operation.Id) || seenOperations.Add(operation.Id)))
                {
                    yield return operation;
                }
            }

            if (!page.HasNext)
            {
                yield break;
            }

            cursor = page.NextCursor;
            if (string.IsNullOrWhiteSpace(cursor) || !cursors.Add(cursor))
            {
                throw new InvalidOperationException("T-Invest returned a missing or repeated operations cursor.");
            }
        }
    }

    /// <summary>
    /// Получает справочную информацию об инструменте.
    /// </summary>
    /// <param name="instrumentUid">Уникальный идентификатор инструмента T-Invest.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Контракт справочных данных инструмента.</returns>
    public async Task<InstrumentDto> GetInstrumentAsync(
        string instrumentUid,
        CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<InstrumentResponse>(
            "InstrumentsService/GetInstrumentBy",
            new
            {
                idType = "INSTRUMENT_ID_TYPE_UID", id = instrumentUid
            },
            cancellationToken);

        return response.Instrument;
    }

    /// <summary>
    /// Получает подробные данные актива.
    /// </summary>
    /// <param name="assetUid">Уникальный идентификатор актива T-Invest.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Контракт актива или <see langword="null"/>, если API не вернул данные.</returns>
    public async Task<AssetDto?> GetAssetAsync(string assetUid, CancellationToken cancellationToken = default)
    {
        var response =
            await PostAsync<AssetResponse>("InstrumentsService/GetAssetBy", new { id = assetUid }, cancellationToken);

        return response.Asset;
    }

    /// <summary>
    /// Получает параметры облигации.
    /// </summary>
    /// <param name="instrumentUid">Уникальный идентификатор облигации T-Invest.</param>
    /// <param name="cancellationToken">Токен отмены HTTP-запроса.</param>
    /// <returns>Контракт параметров облигации или <see langword="null"/>, если API не вернул данные.</returns>
    public async Task<BondDto?> GetBondAsync(string instrumentUid, CancellationToken cancellationToken = default)
    {
        var response = await PostAsync<BondResponse>(
            "InstrumentsService/BondBy",
            new { idType = "INSTRUMENT_ID_TYPE_UID", id = instrumentUid },
            cancellationToken);

        return response.Instrument;
    }

    private static bool MatchesPosition(OperationDto operation, string accountId, PortfolioPositionDto position)
    {
        if (!string.IsNullOrWhiteSpace(operation.BrokerAccountId) && operation.BrokerAccountId != accountId)
        {
            return false;
        }

        // У старых операций может быть только FIGI. По имени эмитента нельзя отличить разные выпуски.
        return !string.IsNullOrWhiteSpace(operation.InstrumentUid)
            ? string.Equals(operation.InstrumentUid, position.InstrumentUid, StringComparison.OrdinalIgnoreCase)
            : !string.IsNullOrWhiteSpace(operation.Figi) &&
              string.Equals(operation.Figi, position.Figi, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<TResponse> PostAsync<TResponse>(
        string method,
        object request,
        CancellationToken cancellationToken)
    {
        var token = options.Value.Token;
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new InvalidOperationException(
                "T-Invest token is not configured. Set TInvest:Token via User Secrets or TInvest__Token.");
        }

        var service = method[..method.IndexOf('/')];
        for (var attempt = 0; ; attempt++)
        {
            await WaitForServiceAsync(service, cancellationToken);
            using var message = new HttpRequestMessage(HttpMethod.Post, $"{ApiPrefix}{method}")
            {
                Content = JsonContent.Create(request, options: _jsonOptions)
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await httpClient.SendAsync(message, cancellationToken);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var delay = PauseService(service, response.Headers);
                if (attempt == MaxRetries)
                {
                    throw new HttpRequestException(
                        $"T-Invest returned HTTP 429 for {method} after {attempt + 1} attempts.",
                        null, response.StatusCode);
                }

                logger?.LogWarning(
                    "T-Invest returned HTTP 429 for {Method}. Retrying in {Seconds}s ({Retry}/{MaxRetries}).",
                    method, Math.Ceiling(delay.TotalSeconds), attempt + 1, MaxRetries);
                continue;
            }

            response.EnsureSuccessStatusCode();
            if (GetRateLimitValue(response.Headers, "x-ratelimit-remaining") == 0)
            {
                var delay = PauseService(service, response.Headers);
                logger?.LogInformation("T-Invest {Service} limit reached. Pausing requests for {Seconds}s.",
                    service, Math.Ceiling(delay.TotalSeconds));
            }

            return await response.Content.ReadFromJsonAsync<TResponse>(_jsonOptions, cancellationToken) ??
                   throw new InvalidOperationException($"T-Invest returned an empty response for {method}.");
        }
    }

    private async Task WaitForServiceAsync(string service, CancellationToken cancellationToken)
    {
        // Пока запрос ждал, параллельный ответ мог продлить паузу для всего сервиса.
        while (_resumeAt.TryGetValue(service, out var resumeAt))
        {
            var remaining = resumeAt - _clock.GetUtcNow();
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            var delay = TimeSpan.FromMilliseconds(Math.Ceiling(remaining.TotalMilliseconds));
            await Task.Delay(delay, _clock, cancellationToken);
        }
    }

    private TimeSpan PauseService(string service, HttpResponseHeaders headers)
    {
        var now = _clock.GetUtcNow();
        var resumeAt = now + GetRetryDelay(headers, now);
        var deadline = _resumeAt.AddOrUpdate(service, resumeAt, (_, current) => current > resumeAt ? current : resumeAt);
        return deadline - now;
    }

    private static TimeSpan GetRetryDelay(HttpResponseHeaders headers, DateTimeOffset now)
    {
        var retryAfter = headers.RetryAfter?.Delta ?? headers.RetryAfter?.Date - now;
        if (retryAfter is { TotalSeconds: > 0 and <= MaxRetryDelaySeconds })
        {
            return retryAfter.Value;
        }

        // T-Invest передаёт целые секунды до сброса минутного лимита. Даём счётчику ещё секунду на обновление.
        var seconds = GetRateLimitValue(headers, "x-ratelimit-reset");
        if (seconds is >= 0 and < MaxRetryDelaySeconds)
        {
            return TimeSpan.FromSeconds(seconds.Value + 1);
        }

        return retryAfter <= TimeSpan.Zero ? TimeSpan.FromSeconds(1) : TimeSpan.FromMinutes(1);
    }

    private static int? GetRateLimitValue(HttpResponseHeaders headers, string name)
    {
        return headers.TryGetValues(name, out var values) && int.TryParse(values.FirstOrDefault(), out var value)
            ? value
            : null;
    }
}
