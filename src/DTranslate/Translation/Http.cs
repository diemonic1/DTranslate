using System.Net;
using System.Net.Http.Headers;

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

    /// <summary>
    /// Opens a TLS connection to <paramref name="url"/> ahead of time, so the first translation
    /// does not pay for the handshake. Failures are ignored.
    /// </summary>
    public static void Warm(string url) => _ = Task.Run(async () =>
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
        }
        catch (Exception)
        {
            // Only a warm-up; the real request reports its own errors.
        }
    });

    public static TranslationException NetworkError(string service, Exception e) => e switch
    {
        TaskCanceledException => new TranslationException($"{service}: сервер не ответил вовремя.", e),
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
            new TranslationException($"{service}: слишком много запросов, попробуйте позже.", e),
        HttpRequestException { StatusCode: not null } http =>
            new TranslationException($"{service}: ошибка сервера ({(int)http.StatusCode!}).", e),
        _ => new TranslationException($"{service}: нет соединения с сервером.", e),
    };
}
