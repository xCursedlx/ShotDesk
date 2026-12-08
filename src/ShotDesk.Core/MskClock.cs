using System.Diagnostics;

namespace ShotDesk.Core;

/// <summary>Время МСК (UTC+3): сеть (заголовок Date), запасной вариант — системные UTC + 3 ч.</summary>
public sealed class MskClock
{
    /// <summary>Адреса для сверки по очереди: если первый недоступен, пробуется следующий.</summary>
    public static readonly string[] DefaultHosts =
    {
        "https://www.microsoft.com", "https://www.cloudflare.com", "https://www.google.com",
    };

    /// <summary>Получает точное время сервера (UTC) и время ответа; бросает исключение, если адрес недоступен.</summary>
    public delegate Task<(DateTime Utc, TimeSpan Elapsed)> Fetcher(string host, CancellationToken ct);

    readonly Fetcher _fetch;
    readonly string[] _hosts;
    TimeSpan _correction = TimeSpan.Zero;

    public MskClock() : this(null, null) { }

    public MskClock(Fetcher? fetch, string[]? hosts)
    {
        _fetch = fetch ?? HttpFetch;
        _hosts = hosts ?? DefaultHosts;
    }

    public bool Synced { get; private set; }

    /// <summary>Насколько системные часы отличаются от точных (положительное — компьютер спешит). Известно только после сверки.</summary>
    public TimeSpan SystemOffset => -_correction;

    /// <summary>Сверка показала, что часы компьютера заметно уходят: слоты дежурства и неделя считались бы неверно.</summary>
    public static readonly TimeSpan DriftWarn = TimeSpan.FromMinutes(2);
    public event Action<TimeSpan>? DriftDetected;

    public DateTime Now =>
        DateTime.SpecifyKind(DateTime.UtcNow + _correction + TimeSpan.FromHours(3), DateTimeKind.Unspecified);

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    static async Task<(DateTime, TimeSpan)> HttpFetch(string host, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Head, host);
        var sw = Stopwatch.StartNew();
        using var resp = await Http.SendAsync(req, ct);
        sw.Stop();
        if (resp.Headers.Date is not { } d) throw new InvalidOperationException("В ответе нет даты.");
        return (d.UtcDateTime, sw.Elapsed);
    }

    /// <summary>Одна сверка: по очереди пробует адреса, пока один не ответит.</summary>
    public async Task<bool> SyncAsync(CancellationToken ct = default)
    {
        foreach (var host in _hosts)
        {
            try
            {
                var (utc, elapsed) = await _fetch(host, ct);
                _correction = (utc + elapsed / 2) - DateTime.UtcNow;
                Synced = true;
                if (_correction.Duration() >= DriftWarn)
                {
                    AppLog.Write($"Часы компьютера расходятся с точным временем на {_correction.Duration().TotalMinutes:0.#} мин.");
                    DriftDetected?.Invoke(SystemOffset);
                }
                return true;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { AppLog.Write($"Сверка времени ({host}): {ex.Message}"); }
        }
        return false;
    }

    /// <summary>
    /// Сверка в фоне всё время работы: после неудачи повтор через минуту, потом каждые 5 минут (сеть после запуска Windows
    /// поднимается не сразу), после успеха — раз в 6 часов. maxRounds нужен тестам.
    /// </summary>
    public async Task RunSyncLoopAsync(CancellationToken ct, Func<TimeSpan, Task>? delay = null, int maxRounds = int.MaxValue)
    {
        delay ??= t => Task.Delay(t, ct);
        int failures = 0;
        for (int round = 0; round < maxRounds && !ct.IsCancellationRequested; round++)
        {
            var ok = await SyncAsync(ct);
            failures = ok ? 0 : failures + 1;
            await delay(ok ? TimeSpan.FromHours(6) : failures == 1 ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(5));
        }
    }
}
