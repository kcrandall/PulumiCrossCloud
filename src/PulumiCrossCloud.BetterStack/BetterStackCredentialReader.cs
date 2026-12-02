using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Pulumi;

namespace PulumiCrossCloud.BetterStack;

internal sealed class BetterStackCredentialReader(
    Output<string?> zone,
    Output<string?> token,
    Output<string?> endpoint,
    HttpClient? client
)
{
    internal static BetterStackCredentialReader FromProvider(
        Pulumi.BetterStack.Provider? provider,
        HttpClient? client
    )
    {
        var config = new Config("betterstack");
        var zone = provider?.AvailabilityZone ?? Output.Create(config.Get("availabilityZone"));
        var token =
            provider?.ApiToken
            ?? config.GetSecret("apiToken")?.Apply(s => (string?)s)
            ?? Output.Create((string?)null);
        var endpoint = provider?.Endpoint ?? Output.Create(config.Get("endpoint"));
        if (
            provider != null
            && !string.IsNullOrEmpty(
                config.Get("endpoint") ?? Environment.GetEnvironmentVariable("BETTERSTACK_ENDPOINT")
            )
        )
        {
            endpoint = endpoint.Apply(value =>
                string.IsNullOrEmpty(value)
                    ? throw new InvalidOperationException(
                        "Set Endpoint on the explicit Better Stack provider to select its credential API."
                    )
                    : (string?)value
            );
        }
        return new(zone, token, endpoint, client);
    }

    internal static string ResolveBaseUrl(string? zone, string? endpoint)
    {
        if (!string.IsNullOrEmpty(endpoint))
        {
            if (
                Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
                && (uri.Scheme == "https" || uri.Scheme == "http")
                && uri.Query.Length == 0
                && uri.Fragment.Length == 0
                && uri.UserInfo.Length == 0
            )
                return endpoint;
            throw new ArgumentException("Expected an absolute Better Stack API base URL.");
        }

        zone ??= Environment.GetEnvironmentVariable("BETTERSTACK_AVAILABILITY_ZONE");
        if (
            string.IsNullOrEmpty(zone)
            || Uri.CheckHostName(zone) != UriHostNameType.Dns
            || zone.Contains('.')
            || zone.Length > 63
            || !zone.All(c => char.IsAsciiLetterOrDigit(c) || c == '-')
        )
            throw new ArgumentException("Expected a Better Stack availability zone slug.");
        return $"https://{zone}.betterstackcloud.com";
    }

    private static readonly HttpClient Client = new(
        new HttpClientHandler { AllowAutoRedirect = false }
    );

    internal Output<JsonElement> Read(string collection, Output<string> id, string action)
    {
        if (Deployment.Instance.IsDryRun)
            return Output.CreateSecret(
                Pulumi.Utilities.OutputUtilities.CreateUnknown(default(JsonElement))
            );

        return Output.CreateSecret(
            Output
                .Tuple(id, zone, token, endpoint)
                .Apply(values =>
                {
                    var bearer =
                        values.Item3 ?? Environment.GetEnvironmentVariable("BETTERSTACK_API_TOKEN");
                    ArgumentException.ThrowIfNullOrWhiteSpace(bearer);
                    var baseUrl = ResolveBaseUrl(values.Item2, values.Item4);
                    return Fetch(
                        new Uri(
                            $"{baseUrl}/v1/{collection}/{Uri.EscapeDataString(values.Item1)}/{action}"
                        ),
                        bearer
                    );
                })
        );
    }

    private async Task<JsonElement> Fetch(Uri uri, string bearer)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        for (int attempt = 0; ; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            var delay = TimeSpan.FromSeconds(1 << attempt);
            try
            {
                using var response = await (client ?? Client).SendAsync(request, timeout.Token);
                if (response.IsSuccessStatusCode)
                {
                    using var document = JsonDocument.Parse(
                        await response.Content.ReadAsStringAsync(timeout.Token)
                    );
                    return document.RootElement.Clone();
                }
                if (
                    attempt >= 5
                    || (
                        response.StatusCode
                            is not (
                                HttpStatusCode.Conflict
                                or HttpStatusCode.Locked
                                or HttpStatusCode.TooManyRequests
                            )
                        && (int)response.StatusCode < 500
                    )
                )
                    throw new HttpRequestException(
                        $"Better Stack credential lookup returned HTTP {(int)response.StatusCode}."
                    );
                var retry = response.Headers.RetryAfter;
                delay = retry?.Delta ?? retry?.Date - DateTimeOffset.UtcNow ?? delay;
            }
            catch (HttpRequestException ex)
                when (attempt < 5
                    && ex.HttpRequestError
                        is HttpRequestError.ConnectionError
                            or HttpRequestError.NameResolutionError
                            or HttpRequestError.ResponseEnded
                )
            {
                // The credential lookup is a read-only GET. Retry transient transport failures with backoff.
            }
            await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, timeout.Token);
        }
    }
}
