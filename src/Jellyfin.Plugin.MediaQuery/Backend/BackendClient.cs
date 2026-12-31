using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediaQuery.Configuration;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaQuery.Backend;

/// <summary>Talks to the external REST APIs. Every outgoing request is built from the .env templates.</summary>
public sealed class BackendClient : IDisposable
{
    /// <summary>Named HttpClient used for backend calls.</summary>
    public const string HttpClientName = "MediaQuery";

    private static readonly TimeSpan ItemCacheDuration = TimeSpan.FromHours(2);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<BackendClient> _logger;
    private readonly MemoryCache _items = new(new MemoryCacheOptions { SizeLimit = 20_000 });

    // Per-process key used to sign proxied image URLs, so the anonymous image endpoint can only fetch
    // URLs that this server produced itself from backend responses (no open proxy / SSRF).
    private readonly byte[] _signingKey = RandomNumberGenerator.GetBytes(32);

    /// <summary>Initializes a new instance of the <see cref="BackendClient"/> class.</summary>
    /// <param name="httpClientFactory">HTTP client factory.</param>
    /// <param name="logger">Logger.</param>
    public BackendClient(IHttpClientFactory httpClientFactory, ILogger<BackendClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    /// <summary>Searches a backend.</summary>
    /// <param name="settings">Global settings.</param>
    /// <param name="backend">Backend.</param>
    /// <param name="query">User query.</param>
    /// <param name="user">Calling user.</param>
    /// <param name="lang">UI language, for confirmation texts.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Normalized results.</returns>
    public async Task<IReadOnlyList<SearchResultDto>> SearchAsync(MediaQuerySettings settings, BackendSettings backend, string query, CallerInfo user, string? lang, CancellationToken ct)
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["query"] = query,
            ["limit"] = backend.MaxResults.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ["user"] = user.UserName,
            ["userId"] = user.UserId,
            ["backend"] = backend.Key,
        };

        using var response = await SendAsync(settings, backend, backend.Search, vars, null, ct).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new BackendException((int)response.StatusCode, $"Search failed: {(int)response.StatusCode} {response.ReasonPhrase}", Truncate(body));
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(body);
        }
        catch (JsonException ex)
        {
            throw new BackendException(502, "The search API did not return JSON.", ex.Message);
        }

        using (doc)
        {
            var results = new List<SearchResultDto>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var elements = JsonPath.Select(doc.RootElement, backend.ResultsPath)
                .SelectMany(e => e.ValueKind == JsonValueKind.Array ? (IEnumerable<JsonElement>)e.EnumerateArray() : new[] { e });

            foreach (var element in elements)
            {
                if (element.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = JsonPath.SelectString(element, backend.IdPath);
                if (string.IsNullOrEmpty(id) || !seen.Add(id))
                {
                    continue;
                }

                var item = element.Clone();
                _items.Set(CacheKey(backend.Scope, id), item, new MemoryCacheEntryOptions { Size = 1, SlidingExpiration = ItemCacheDuration });

                results.Add(new SearchResultDto
                {
                    Id = id,
                    Title = Fallback(Template.RenderDisplay(backend.TitleTemplate, item), id),
                    Subtitle = NullIfEmpty(Template.RenderDisplay(backend.SubtitleTemplate, item)),
                    Aside = NullIfEmpty(Template.RenderDisplay(backend.AsideTemplate, item)),
                    Overview = NullIfEmpty(Template.RenderDisplay(backend.OverviewTemplate, item)),
                    Image = ImageUrl(backend, item),
                    Confirm = ConfirmTexts(backend, item, id, user, lang),
                });

                if (results.Count >= backend.MaxResults)
                {
                    break;
                }
            }

            return results;
        }
    }

    /// <summary>Runs an action on one id.</summary>
    /// <param name="settings">Global settings.</param>
    /// <param name="backend">Backend.</param>
    /// <param name="action">Action.</param>
    /// <param name="id">Result id.</param>
    /// <param name="user">Calling user.</param>
    /// <param name="lang">UI language for messages.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Outcome.</returns>
    public async Task<ActionResultDto> RunActionAsync(MediaQuerySettings settings, BackendSettings backend, ActionSettings action, string id, CallerInfo user, string? lang, CancellationToken ct)
    {
        JsonElement? item = _items.TryGetValue(CacheKey(backend.Scope, id), out JsonElement cached) ? cached : null;
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["id"] = id,
            ["user"] = user.UserName,
            ["userId"] = user.UserId,
            ["backend"] = backend.Key,
            ["action"] = action.Key,
        };

        try
        {
            using var response = await SendAsync(settings, backend, action.Request, vars, item, ct).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            string? message = null;
            if (action.ResultMessagePath is not null && body.Length > 0)
            {
                try
                {
                    using var doc = JsonDocument.Parse(body);
                    message = JsonPath.SelectString(doc.RootElement, action.ResultMessagePath);
                }
                catch (JsonException)
                {
                    // Not JSON: no message.
                }
            }

            var ok = response.IsSuccessStatusCode;
            if (ok)
            {
                message ??= action.SuccessMessage.For(lang) is { } m ? Template.Render(m, vars, item, TemplateEscaping.None) : null;
            }
            else
            {
                _logger.LogWarning(
                    "Media Query: action {Backend}/{Action} for {Id} failed with {Status}: {Body}",
                    backend.Key,
                    action.Key,
                    id,
                    (int)response.StatusCode,
                    Truncate(body));
                message ??= $"{(int)response.StatusCode} {response.ReasonPhrase}";
            }

            return new ActionResultDto { Id = id, Success = ok, Status = (int)response.StatusCode, Message = message };
        }
        catch (BackendException ex)
        {
            return new ActionResultDto { Id = id, Success = false, Status = ex.Status, Message = ex.Message };
        }
    }

    /// <summary>Fetches a proxied image after checking its signature.</summary>
    /// <param name="settings">Global settings.</param>
    /// <param name="backend">Backend.</param>
    /// <param name="url">Image URL.</param>
    /// <param name="signature">Signature.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The response (caller disposes) or null when the signature is invalid.</returns>
    public async Task<HttpResponseMessage?> GetImageAsync(MediaQuerySettings settings, BackendSettings backend, string url, string signature, CancellationToken ct)
    {
        var expected = Sign(backend.Scope, url);
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(expected), Encoding.ASCII.GetBytes(signature ?? string.Empty)))
        {
            return null;
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        foreach (var (name, value) in backend.Headers)
        {
            request.Headers.TryAddWithoutValidation(name, value);
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = settings.Timeout;
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public void Dispose() => _items.Dispose();

    /// <summary>Resolves a rendered path against the base URL.</summary>
    /// <param name="baseUrl">Base URL (ends with '/').</param>
    /// <param name="pathOrUrl">Rendered path or absolute URL.</param>
    /// <returns>Absolute URL.</returns>
    internal static Uri Resolve(Uri baseUrl, string pathOrUrl, bool relativeToBase = true)
    {
        if (Uri.TryCreate(pathOrUrl, UriKind.Absolute, out var abs) && (abs.Scheme == Uri.UriSchemeHttp || abs.Scheme == Uri.UriSchemeHttps))
        {
            return abs;
        }

        // Configured paths are relative to the base URL even with a leading '/'; URLs that come from
        // API responses (images) follow normal URL rules, where '/x' means the root of the host.
        return new Uri(baseUrl, relativeToBase ? pathOrUrl.TrimStart('/') : pathOrUrl);
    }

    private static string CacheKey(string backend, string id) => backend + "\n" + id;

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    private static string Fallback(string s, string fallback) => s.Length == 0 ? fallback : s;

    private static string Truncate(string s) => s.Length > 500 ? s[..500] + "…" : s;

    /// <summary>Confirmation texts are rendered here because they may use any field of the raw result.</summary>
    private static Dictionary<string, string>? ConfirmTexts(BackendSettings backend, JsonElement item, string id, CallerInfo user, string? lang)
    {
        Dictionary<string, string>? texts = null;
        foreach (var action in backend.Actions)
        {
            if (!action.Confirm || action.ConfirmText.For(lang) is not { } template)
            {
                continue;
            }

            var vars = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["id"] = id,
                ["user"] = user.UserName,
                ["userId"] = user.UserId,
                ["backend"] = backend.Key,
                ["action"] = action.Key,
            };
            texts ??= new Dictionary<string, string>(StringComparer.Ordinal);
            texts[action.Key] = Template.Render(template, vars, item, TemplateEscaping.None);
        }

        return texts;
    }

    private string? ImageUrl(BackendSettings backend, JsonElement item)
    {
        if (backend.ImageTemplate.Length == 0)
        {
            return null;
        }

        var rendered = Template.Render(backend.ImageTemplate, null, item, TemplateEscaping.None).Trim();
        if (rendered.Length == 0)
        {
            return null;
        }

        var url = Resolve(backend.BaseUrl, rendered, relativeToBase: false).ToString();
        if (!backend.ImageProxy)
        {
            return url;
        }

        return $"MediaQuery/{backend.Key}/Image?u={Uri.EscapeDataString(url)}&s={Sign(backend.Scope, url)}"
            + (backend.TabKey is null ? string.Empty : "&tab=" + Uri.EscapeDataString(backend.TabKey));
    }

    private string Sign(string backend, string url)
    {
        var mac = HMACSHA256.HashData(_signingKey, Encoding.UTF8.GetBytes(backend + "\n" + url));
        return Convert.ToHexString(mac.AsSpan(0, 16)).ToLowerInvariant();
    }

    private async Task<HttpResponseMessage> SendAsync(
        MediaQuerySettings settings,
        BackendSettings backend,
        RequestTemplate template,
        IReadOnlyDictionary<string, string> vars,
        JsonElement? item,
        CancellationToken ct)
    {
        var url = Resolve(backend.BaseUrl, Template.Render(template.Path, vars, item, TemplateEscaping.Url));
        using var request = new HttpRequestMessage(new HttpMethod(template.Method), url);

        if (template.Body is not null && template.Method != "GET")
        {
            var isJson = template.ContentType.Contains("json", StringComparison.OrdinalIgnoreCase);
            var isForm = template.ContentType.Contains("x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase);
            var body = Template.Render(
                template.Body,
                vars,
                item,
                isJson ? TemplateEscaping.Json : isForm ? TemplateEscaping.Url : TemplateEscaping.None);
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(template.ContentType);
        }

        foreach (var (name, value) in backend.Headers.Concat(template.Headers))
        {
            if (name.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var rendered = Template.Render(value, vars, item, TemplateEscaping.None);
            request.Headers.Remove(name);
            request.Headers.TryAddWithoutValidation(name, rendered);
        }

        if (!request.Headers.Accept.Any())
        {
            request.Headers.TryAddWithoutValidation("Accept", "application/json");
        }

        var client = _httpClientFactory.CreateClient(HttpClientName);
        client.Timeout = Timeout.InfiniteTimeSpan;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(settings.Timeout);

        _logger.LogDebug("Media Query: {Method} {Url}", template.Method, url);
        try
        {
            return await client.SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new BackendException(504, $"The {backend.Key} API did not answer within {settings.Timeout.TotalSeconds:0} s.", url.Host);
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Media Query: request to {Url} failed", url);
            throw new BackendException(502, $"The {backend.Key} API is unreachable.", ex.Message);
        }
    }
}

/// <summary>Error talking to a backend.</summary>
public sealed class BackendException : Exception
{
    /// <summary>Initializes a new instance of the <see cref="BackendException"/> class.</summary>
    /// <param name="status">HTTP status to report.</param>
    /// <param name="message">User facing message.</param>
    /// <param name="detail">Detail for admins.</param>
    public BackendException(int status, string message, string? detail)
        : base(message)
    {
        Status = status;
        Detail = detail;
    }

    /// <summary>Gets the HTTP status.</summary>
    public int Status { get; }

    /// <summary>Gets the detail.</summary>
    public string? Detail { get; }
}

/// <summary>Who is calling.</summary>
/// <param name="UserId">Jellyfin user id (N format).</param>
/// <param name="UserName">Jellyfin user name.</param>
/// <param name="IsAdmin">Whether the user is an administrator.</param>
public sealed record CallerInfo(string UserId, string UserName, bool IsAdmin);

/// <summary>A normalized search result sent to the web client.</summary>
public sealed class SearchResultDto
{
    /// <summary>Gets the id returned by the backend.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets the title.</summary>
    [JsonPropertyName("title")]
    public required string Title { get; init; }

    /// <summary>Gets the secondary text.</summary>
    [JsonPropertyName("subtitle")]
    public string? Subtitle { get; init; }

    /// <summary>Gets the aside text.</summary>
    [JsonPropertyName("aside")]
    public string? Aside { get; init; }

    /// <summary>Gets the overview.</summary>
    [JsonPropertyName("overview")]
    public string? Overview { get; init; }

    /// <summary>Gets the image URL (absolute, or relative to the Jellyfin server when proxied).</summary>
    [JsonPropertyName("image")]
    public string? Image { get; init; }

    /// <summary>Gets rendered confirmation texts, keyed by action.</summary>
    [JsonPropertyName("confirm")]
    public Dictionary<string, string>? Confirm { get; init; }
}

/// <summary>Result of an action on one id.</summary>
public sealed class ActionResultDto
{
    /// <summary>Gets the id.</summary>
    [JsonPropertyName("id")]
    public required string Id { get; init; }

    /// <summary>Gets a value indicating whether the backend answered 2xx.</summary>
    [JsonPropertyName("success")]
    public bool Success { get; init; }

    /// <summary>Gets the backend HTTP status.</summary>
    [JsonPropertyName("status")]
    public int Status { get; init; }

    /// <summary>Gets the message to show.</summary>
    [JsonPropertyName("message")]
    public string? Message { get; init; }
}
