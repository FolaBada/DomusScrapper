using System;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DomusScrapper
{
    public static partial class DomusScraper
    {
         private static readonly HttpClient _http = new(new HttpClientHandler
        {
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
        })
        {
            Timeout = TimeSpan.FromSeconds(25)
        };

        private const string POST_ENDPOINT = "https://www.hh24tech.com/connector/index.php";

        private static async Task<(bool ok, string? body)> PostJsonWithRetryAsync<T>(
            string url, T payload, int maxAttempts = 4)
        {
            var json = JsonSerializer.Serialize(payload, new JsonSerializerOptions
            {
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
                WriteIndented = false
            });

            Exception? lastEx = null;

            for (int attempt = 1; attempt <= maxAttempts; attempt++)
            {
                try
                {
                    using var content = new StringContent(json, Encoding.UTF8, "application/json");
                    using var resp = await _http.PostAsync(url, content);
                    var respBody = await resp.Content.ReadAsStringAsync();

                    if ((int)resp.StatusCode >= 200 && (int)resp.StatusCode < 300)
                        return (true, respBody);

                    if (resp.StatusCode is HttpStatusCode.RequestTimeout
                        or HttpStatusCode.TooManyRequests
                        or HttpStatusCode.BadGateway
                        or HttpStatusCode.ServiceUnavailable
                        or HttpStatusCode.GatewayTimeout)
                    {
                        await Task.Delay(400 * attempt * attempt + Random.Shared.Next(0, 250));
                        continue;
                    }

                    return (false, $"HTTP {(int)resp.StatusCode}: {resp.ReasonPhrase}; body: {respBody}");
                }
                catch (Exception ex)
                {
                    lastEx = ex;
                    await Task.Delay(400 * attempt * attempt + Random.Shared.Next(0, 250));
                }
            }

            return (false, $"post-failed after {maxAttempts} attempts: {lastEx?.Message}");
        }

    }
}


