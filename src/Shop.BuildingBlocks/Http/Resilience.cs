using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Shop.BuildingBlocks.Http;

/// <summary>
/// A downstream that cannot be reached: the circuit is open, or every attempt of the call failed at
/// the transport level. The BFFs answer <c>503</c> for it instead of hanging on a dead service.
/// </summary>
public sealed class DownstreamUnavailableException : Exception
{
    /// <summary>Creates the exception for one downstream.</summary>
    /// <param name="downstream">Client name of the downstream, for example <c>recommendation</c>.</param>
    /// <param name="message">What happened.</param>
    /// <param name="inner">The transport failure, when there is one.</param>
    public DownstreamUnavailableException(string downstream, string message, Exception? inner = null)
        : base($"{downstream}: {message}", inner) => Downstream = downstream;

    /// <summary>Client name of the downstream that failed.</summary>
    public string Downstream { get; }
}

/// <summary>
/// Consecutive-failure circuit breaker shared by every call of a downstream. It lives outside the
/// <see cref="HttpClient"/> pipeline on purpose: <see cref="IHttpClientFactory"/> rotates handlers, and a
/// breaker that resets with them would never reach its threshold. One instance per process, state per
/// client name.
/// </summary>
public sealed class DownstreamCircuitBreaker
{
    private readonly ConcurrentDictionary<string, Failure> _failures = new(StringComparer.Ordinal);

    /// <summary>Whether the circuit of <paramref name="downstream"/> is open right now.</summary>
    /// <param name="downstream">Client name of the downstream.</param>
    /// <param name="now">Current instant, injected so a test does not have to wait.</param>
    /// <param name="openUntil">When the next request may be tried, when the circuit is open.</param>
    /// <returns><c>true</c> when calls must fail fast.</returns>
    public bool IsOpen(string downstream, DateTimeOffset now, out DateTimeOffset openUntil)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downstream);

        if (_failures.TryGetValue(downstream, out Failure? failure)
            && failure.OpenUntil is { } until
            && until > now)
        {
            openUntil = until;

            return true;
        }

        openUntil = DateTimeOffset.MinValue;

        return false;
    }

    /// <summary>Records a call that succeeded, which closes the circuit.</summary>
    /// <param name="downstream">Client name of the downstream.</param>
    public void RecordSuccess(string downstream)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downstream);

        _failures.TryRemove(downstream, out _);
    }

    /// <summary>Records a call that failed and opens the circuit on the threshold.</summary>
    /// <param name="downstream">Client name of the downstream.</param>
    /// <param name="now">Current instant.</param>
    /// <param name="options">Thresholds.</param>
    public void RecordFailure(string downstream, DateTimeOffset now, DownstreamResilienceOptions options)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(downstream);
        ArgumentNullException.ThrowIfNull(options);

        _failures.AddOrUpdate(
            downstream,
            _ => new Failure(1, null),
            (_, existing) =>
            {
                int consecutive = existing.Consecutive + 1;

                return consecutive >= options.CircuitFailureThreshold
                    ? new Failure(consecutive, now + options.CircuitBreak)
                    : new Failure(consecutive, null);
            });
    }

    private sealed record Failure(int Consecutive, DateTimeOffset? OpenUntil);
}

/// <summary>
/// Timeout, bounded retry and circuit breaker for one downstream client, in that order: every attempt
/// has its own timeout, only a call that is safe to repeat is repeated, and an open circuit fails fast
/// instead of waiting for a service that is already known to be down.
/// </summary>
public sealed class ResilienceHandler(
    string downstream,
    DownstreamCircuitBreaker breaker,
    IOptions<DownstreamResilienceOptions> options,
    ILogger<ResilienceHandler> logger) : DelegatingHandler
{
    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        DownstreamResilienceOptions settings = options.Value;
        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (breaker.IsOpen(downstream, now, out DateTimeOffset openUntil))
        {
            logger.LogWarning(
                "The circuit of {Downstream} is open until {OpenUntil}; failing fast",
                downstream,
                openUntil);

            throw new DownstreamUnavailableException(
                downstream,
                $"the circuit is open until {openUntil:O} after repeated failures");
        }

        // A previous message was already sent, so the body has to be read once here and replayed per
        // attempt: an HttpRequestMessage cannot be sent twice.
        byte[]? body = request.Content is null
            ? null
            : await request.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);

        int attempts = IsSafeToRepeat(request.Method) ? settings.MaxAttempts : 1;
        Exception? last = null;

        for (int attempt = 1; attempt <= attempts; attempt++)
        {
            using HttpRequestMessage copy = Clone(request, body);
            using CancellationTokenSource timeout =
                CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(settings.Timeout);

            try
            {
                HttpResponseMessage response = await base.SendAsync(copy, timeout.Token).ConfigureAwait(false);

                if (!IsTransient(response.StatusCode) || attempt == attempts)
                {
                    if (IsTransient(response.StatusCode))
                    {
                        breaker.RecordFailure(downstream, DateTimeOffset.UtcNow, settings);
                    }
                    else
                    {
                        breaker.RecordSuccess(downstream);
                    }

                    return response;
                }

                logger.LogWarning(
                    "{Downstream} answered {StatusCode} on attempt {Attempt} of {Attempts}",
                    downstream,
                    (int)response.StatusCode,
                    attempt,
                    attempts);

                response.Dispose();
            }
            catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
            {
                // The per-attempt timeout fired: the downstream is slow, which is as bad as absent.
                last = exception;
            }
            catch (HttpRequestException exception)
            {
                last = exception;
            }

            if (attempt < attempts)
            {
                TimeSpan delay = settings.BaseDelay * Math.Pow(2, attempt - 1);

                logger.LogWarning(
                    "{Downstream} failed on attempt {Attempt} of {Attempts} ({Reason}); retrying in {Delay} ms",
                    downstream,
                    attempt,
                    attempts,
                    last?.Message,
                    (int)delay.TotalMilliseconds);

                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
            }
        }

        breaker.RecordFailure(downstream, DateTimeOffset.UtcNow, settings);

        throw new DownstreamUnavailableException(
            downstream,
            $"every attempt failed after {settings.Timeout.TotalSeconds:0.#} s",
            last);
    }

    private static bool IsSafeToRepeat(HttpMethod method) =>
        HttpMethod.Get == method || HttpMethod.Head == method;

    private static bool IsTransient(HttpStatusCode status) =>
        status is HttpStatusCode.RequestTimeout
            or HttpStatusCode.TooManyRequests
            or HttpStatusCode.BadGateway
            or HttpStatusCode.ServiceUnavailable
            or HttpStatusCode.GatewayTimeout
        || (int)status >= 500;

    private static HttpRequestMessage Clone(HttpRequestMessage request, byte[]? body)
    {
        var copy = new HttpRequestMessage(request.Method, request.RequestUri) { Version = request.Version };

        foreach ((string header, IEnumerable<string> values) in request.Headers)
        {
            copy.Headers.TryAddWithoutValidation(header, values);
        }

        if (body is not null)
        {
            copy.Content = new ByteArrayContent(body);

            if (request.Content is not null)
            {
                foreach ((string header, IEnumerable<string> values) in request.Content.Headers)
                {
                    copy.Content.Headers.TryAddWithoutValidation(header, values);
                }
            }
        }

        return copy;
    }
}
