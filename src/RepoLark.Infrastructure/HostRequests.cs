using System.Net.Http.Headers;
using System.Text.Json;
using RepoLark.Core;

namespace RepoLark.Infrastructure;

// What every kind of host needs to be asked safely: no redirect is followed here, no cookie is kept, an answer has a
// longest size and a longest time, and a failure says whether the request can have arrived.
internal sealed class HostRequests(HostType type, HttpMessageHandler? handler, TimeSpan? patience) : IDisposable
{
    private const int LongestAnswer = 8 * 1024 * 1024;

    // Made for the first request, so an app without an account has none.
    private readonly Lazy<HttpClient> _http = new(() => new(handler ?? new SocketsHttpHandler
    {
        AllowAutoRedirect = false, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(15),
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    }) { Timeout = Timeout.InfiniteTimeSpan, MaxResponseContentBufferSize = LongestAnswer });
    private readonly TimeSpan _patience = patience ?? TimeSpan.FromSeconds(30);

    public void Dispose()
    {
        if (_http.IsValueCreated) _http.Value.Dispose();
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
    {
        var sends = request.Method != HttpMethod.Get;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        limit.CancelAfter(_patience);
        // What the network says is left out, as it can name proxies and addresses.
        try
        {
            return await _http.Value.SendAsync(request, limit.Token);
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested)
        {
            throw new HostException(type, HostProblem.Unavailable) { MayHaveHappened = sends };
        }
        catch (HttpRequestException ex)
        {
            // These end it before anything was sent.
            var unsent = ex.HttpRequestError is HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError
                or HttpRequestError.SecureConnectionError or HttpRequestError.ProxyTunnelError;
            throw new HostException(type, ex.HttpRequestError switch
            {
                HttpRequestError.SecureConnectionError => HostProblem.Insecure,
                HttpRequestError.ConfigurationLimitExceeded => HostProblem.Unreadable,
                _ => HostProblem.Offline
            }) { MayHaveHappened = sends && !unsent };
        }
        catch (IOException)
        {
            throw new HostException(type, HostProblem.Offline) { MayHaveHappened = sends };
        }
    }

    // An answer of another shape than the host's. After a request that changes something, it says nothing about the outcome.
    public async Task<T> ReadAsync<T>(Func<Task<T>> read, bool sends = false)
    {
        try
        {
            return await read();
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException or OverflowException)
        {
            // The parser's own words can quote the answer.
            throw new HostException(type, HostProblem.Unreadable) { MayHaveHappened = sends };
        }
    }

    public static string? Text(JsonElement from, string name) =>
        from.ValueKind == JsonValueKind.Object && from.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static string? Header(HttpResponseHeaders headers, string name) =>
        headers.TryGetValues(name, out var values) ? values.FirstOrDefault()?.Trim() : null;
}
