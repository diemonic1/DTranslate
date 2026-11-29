using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using DTranslate.Localization;
using DTranslate.Util;

namespace DTranslate.Translation;

/// <summary>The one HTTP client the app uses, so connections are pooled and stay warm.</summary>
internal static class Http
{
    public const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/138.0.0.0 Safari/537.36";

    public static readonly HttpClient Client = Create();

    private static HttpClient Create()
    {
        var handler = new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
            PooledConnectionLifetime = TimeSpan.FromMinutes(15),
            UseCookies = false,
            ConnectCallback = ConnectAsync,
        };
        var client = new HttpClient(new LoggingHandler(handler)) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>The default connection, with DNS and TCP connect timed for the log.</summary>
    private static async ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        var endpoint = context.DnsEndPoint;
        var watch = Stopwatch.StartNew();
        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(endpoint.Host, ct);
        }
        catch (Exception e)
        {
            Log.Error($"HTTP: DNS for {endpoint.Host} failed after {watch.ElapsedMilliseconds} ms", e);
            throw;
        }
        var dns = watch.ElapsedMilliseconds;
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(addresses, endpoint.Port, ct);
            Log.Info($"HTTP: connected to {endpoint.Host}:{endpoint.Port} ({socket.RemoteEndPoint}): DNS {dns} ms, TCP {watch.ElapsedMilliseconds - dns} ms");
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch (Exception e)
        {
            Log.Error($"HTTP: connecting to {endpoint.Host}:{endpoint.Port} failed after {watch.ElapsedMilliseconds} ms (DNS {dns} ms)", e);
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Logs every request: host and path only, never the query or body with the user's text.</summary>
    private sealed class LoggingHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var target = request.RequestUri is { } uri ? $"{uri.Host}{uri.AbsolutePath}" : "?";
            var watch = Stopwatch.StartNew();
            Log.Info($"HTTP: {request.Method} {target} started");
            try
            {
                var response = await base.SendAsync(request, ct);
                var encoding = string.Join(",", response.Content.Headers.ContentEncoding);
                Log.Info($"HTTP: {request.Method} {target} -> {(int)response.StatusCode} in {watch.ElapsedMilliseconds} ms (headers), " +
                         $"HTTP/{response.Version}, encoding {(encoding.Length > 0 ? encoding : "none")}, " +
                         $"length {response.Content.Headers.ContentLength?.ToString() ?? "?"}");
                return response;
            }
            catch (Exception e)
            {
                Log.Error($"HTTP: {request.Method} {target} failed after {watch.ElapsedMilliseconds} ms", e);
                throw;
            }
        }
    }

    /// <summary>
    /// Reads the body as text, logging when each piece arrived (sizes and times only): a long gap
    /// before a piece is the network, a long gap with no piece missing is the app itself.
    /// </summary>
    public static async Task<string> ReadBodyAsync(HttpResponseMessage response, string service, Stopwatch watch, CancellationToken ct)
    {
        var started = watch.ElapsedMilliseconds;
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        Log.Info($"{service}: body stream open at {watch.ElapsedMilliseconds} ms (+{watch.ElapsedMilliseconds - started} ms)");
        using var body = new MemoryStream();
        var buffer = new byte[16 * 1024];
        var pieces = new List<string>();
        var last = watch.ElapsedMilliseconds;
        int read;
        while ((read = await stream.ReadAsync(buffer, ct)) > 0)
        {
            body.Write(buffer, 0, read);
            var now = watch.ElapsedMilliseconds;
            pieces.Add($"{read} B +{now - last} ms");
            last = now;
        }
        var end = watch.ElapsedMilliseconds;
        pieces.Add($"end +{end - last} ms");
        Log.Info($"{service}: body {body.Length} bytes read in {end - started} ms, thread {Environment.CurrentManagedThreadId}: {string.Join(", ", pieces)}");
        return BodyEncoding(response).GetString(body.GetBuffer(), 0, (int)body.Length);
    }

    private static System.Text.Encoding BodyEncoding(HttpResponseMessage response)
    {
        var charset = response.Content.Headers.ContentType?.CharSet?.Trim('"');
        if (string.IsNullOrEmpty(charset)) return System.Text.Encoding.UTF8;
        try { return System.Text.Encoding.GetEncoding(charset); }
        catch (ArgumentException) { return System.Text.Encoding.UTF8; }
    }

    // Hosts being warmed right now: the translator and the dictionary may share one.
    private static readonly HashSet<string> Warming = new();

    /// <summary>
    /// Opens a TLS connection to <paramref name="url"/> ahead of time, so the first translation
    /// does not pay for DNS and the handshake. Right after Windows starts the network is often not
    /// up yet, so a failed attempt is repeated for a couple of minutes; then it gives up quietly.
    /// </summary>
    public static void Warm(string url)
    {
        lock (Warming)
            if (!Warming.Add(url)) return;
        _ = Task.Run(async () =>
        {
            try
            {
                for (var attempt = 0; attempt < 12; attempt++)
                {
                    try
                    {
                        using var request = new HttpRequestMessage(HttpMethod.Head, url);
                        using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                        return;
                    }
                    catch (Exception)
                    {
                        // Only a warm-up; the real request reports its own errors.
                        Log.Info($"HTTP: warm-up of {url} failed (attempt {attempt + 1}), retrying in 10 s");
                    }
                    await Task.Delay(TimeSpan.FromSeconds(10));
                }
            }
            finally
            {
                lock (Warming) Warming.Remove(url);
            }
        });
    }

    public static TranslationException NetworkError(string service, Exception e) => e switch
    {
        TaskCanceledException => new TranslationException(Loc.T("error.timeout", service), e),
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
            new TranslationException(Loc.T("error.tooManyRequests", service), e),
        HttpRequestException { StatusCode: not null } http =>
            new TranslationException(Loc.T("error.server", service, (int)http.StatusCode!), e),
        _ => new TranslationException(Loc.T("error.noConnection", service), e),
    };
}
