using System.Net;
using System.Net.Http.Headers;
using DTranslate.Localization;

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
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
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
