using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Mime;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Plugin.MediaQuery.Backend;
using Jellyfin.Plugin.MediaQuery.Configuration;
using Jellyfin.Plugin.MediaQuery.Web;
using MediaBrowser.Common.Api;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Plugin.MediaQuery.Api;

/// <summary>REST endpoints used by the injected web client.</summary>
[ApiController]
[Route("MediaQuery")]
public class MediaQueryController : ControllerBase
{
    private const string UserIdClaim = "Jellyfin-UserId";

    private readonly SettingsProvider _settings;
    private readonly BackendClient _backend;
    private readonly IUserManager _userManager;

    /// <summary>Initializes a new instance of the <see cref="MediaQueryController"/> class.</summary>
    /// <param name="settings">Settings.</param>
    /// <param name="backend">Backend client.</param>
    /// <param name="userManager">User manager.</param>
    public MediaQueryController(SettingsProvider settings, BackendClient backend, IUserManager userManager)
    {
        _settings = settings;
        _backend = backend;
        _userManager = userManager;
    }

    /// <summary>Client script (injected into the web client's index.html).</summary>
    /// <returns>JavaScript.</returns>
    [HttpGet("mediaquery.js")]
    [AllowAnonymous]
    public ActionResult GetScript() => Asset("mediaquery.js", "text/javascript; charset=utf-8");

    /// <summary>Client stylesheet.</summary>
    /// <returns>CSS.</returns>
    [HttpGet("mediaquery.css")]
    [AllowAnonymous]
    public ActionResult GetStyle() => Asset("mediaquery.css", "text/css; charset=utf-8");

    /// <summary>What the web client needs to render the buttons and screens. Contains no URLs or secrets.</summary>
    /// <returns>Client configuration.</returns>
    [HttpGet("ClientConfig")]
    [Authorize]
    public ActionResult<object> GetClientConfig()
    {
        var s = _settings.Current;
        var caller = GetCaller();
        if (caller is null || !IsAllowed(s, caller))
        {
            return new { enabled = false, libraryButtons = false, backends = Array.Empty<object>() };
        }

        return new
        {
            enabled = s.Enabled,
            libraryButtons = s.LibraryButtons,
            backends = s.Backends.Values.Select(b => new
            {
                key = b.Key,
                buttonLabel = b.ButtonLabel.ToClient(),
                title = b.Title.ToClient(),
                icon = b.Icon,
                libraryTypes = b.LibraryTypes,
                layout = b.Layout,
                cardShape = b.CardShape,
                minQueryLength = b.MinQueryLength,
                liveSearch = b.LiveSearch,
                searchDelayMs = b.SearchDelayMs,
                defaultAction = b.DefaultAction,
                actions = ClientActions(b, caller),
                tabs = b.Tabs.Select(t => new
                {
                    tab = t.TabKey,
                    tabLabel = t.TabLabel?.ToClient(),
                    layout = t.Layout,
                    cardShape = t.CardShape,
                    minQueryLength = t.MinQueryLength,
                    liveSearch = t.LiveSearch,
                    searchDelayMs = t.SearchDelayMs,
                    defaultAction = t.DefaultAction,
                    actions = ClientActions(t, caller),
                }),
            }),
        };
    }

    private static IEnumerable<object> ClientActions(BackendSettings b, CallerInfo caller)
        => b.Actions.Where(a => caller.IsAdmin || !a.AdminOnly).Select(a => new
        {
            key = a.Key,
            label = a.Label.ToClient(),
            icon = a.Icon,
            confirm = a.Confirm,
        });

    /// <summary>Searches a backend.</summary>
    /// <param name="backend">"music", "movies" or "series".</param>
    /// <param name="query">Search text.</param>
    /// <param name="lang">UI language.</param>
    /// <param name="tab">Search tab (e.g. "albums"); empty = the first tab.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>Results.</returns>
    [HttpGet("{backend}/Search")]
    [Authorize]
    public async Task<ActionResult<object>> Search([FromRoute] string backend, [FromQuery] string? query, [FromQuery] string? lang, [FromQuery] string? tab, CancellationToken ct)
    {
        var s = _settings.Current;
        var caller = GetCaller();
        if (caller is null || !s.Enabled || !IsAllowed(s, caller))
        {
            return Forbid();
        }

        if (!s.Backends.TryGetValue(backend, out var b))
        {
            return NotFound(new { message = $"Unknown backend '{backend}'." });
        }

        b = b.Profile(tab);
        query = (query ?? string.Empty).Trim();
        if (query.Length < b.MinQueryLength)
        {
            return new { query, items = Array.Empty<SearchResultDto>() };
        }

        try
        {
            var items = await _backend.SearchAsync(s, b, query, caller, lang, ct).ConfigureAwait(false);
            return new { query, items };
        }
        catch (BackendException ex)
        {
            return StatusCode(ex.Status is >= 400 and < 600 ? ex.Status : 502, new { message = ex.Message, detail = caller.IsAdmin ? ex.Detail : null });
        }
    }

    /// <summary>Runs an action on one or more result ids.</summary>
    /// <param name="backend">"music", "movies" or "series".</param>
    /// <param name="actionKey">Action key.</param>
    /// <param name="request">Ids and UI language.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>One outcome per id.</returns>
    [HttpPost("{backend}/Actions/{actionKey}")]
    [Authorize]
    [Consumes(MediaTypeNames.Application.Json)]
    public async Task<ActionResult<object>> RunAction([FromRoute] string backend, [FromRoute] string actionKey, [FromBody] ActionRequest request, CancellationToken ct)
    {
        var s = _settings.Current;
        var caller = GetCaller();
        if (caller is null || !s.Enabled || !IsAllowed(s, caller))
        {
            return Forbid();
        }

        if (!s.Backends.TryGetValue(backend, out var b))
        {
            return NotFound(new { message = $"Unknown backend '{backend}'." });
        }

        b = b.Profile(request.Tab);
        var a = b.Actions.FirstOrDefault(x => string.Equals(x.Key, actionKey, StringComparison.OrdinalIgnoreCase));
        if (a is null || (a.AdminOnly && !caller.IsAdmin))
        {
            return NotFound(new { message = $"Unknown action '{actionKey}'." });
        }

        var ids = (request.Ids ?? Array.Empty<string>()).Where(i => !string.IsNullOrWhiteSpace(i)).Distinct(StringComparer.Ordinal).Take(100).ToList();
        if (ids.Count == 0)
        {
            return BadRequest(new { message = "No ids given." });
        }

        var results = new List<ActionResultDto>();
        foreach (var id in ids)
        {
            results.Add(await _backend.RunActionAsync(s, b, a, id, caller, request.Lang, ct).ConfigureAwait(false));
        }

        return new { results };
    }

    /// <summary>Image proxy for backends with MEDIAQUERY_&lt;B&gt;_IMAGE_PROXY=true. Only serves URLs signed by this server.</summary>
    /// <param name="backend">Backend.</param>
    /// <param name="u">Image URL.</param>
    /// <param name="s">Signature.</param>
    /// <param name="tab">Search tab.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The image.</returns>
    [HttpGet("{backend}/Image")]
    [AllowAnonymous]
    public async Task<ActionResult> GetImage([FromRoute] string backend, [FromQuery] string u, [FromQuery] string s, [FromQuery] string? tab, CancellationToken ct)
    {
        var settings = _settings.Current;
        if (!settings.Backends.TryGetValue(backend, out var b) || !(b = b.Profile(tab)).ImageProxy)
        {
            return NotFound();
        }

        HttpResponseMessageHolder holder;
        try
        {
            var response = await _backend.GetImageAsync(settings, b, u, s, ct).ConfigureAwait(false);
            if (response is null)
            {
                return Forbid();
            }

            holder = new HttpResponseMessageHolder(response);
        }
        catch (System.Net.Http.HttpRequestException)
        {
            return StatusCode(StatusCodes.Status502BadGateway);
        }

        HttpContext.Response.RegisterForDispose(holder);
        var r = holder.Response;
        if (!r.IsSuccessStatusCode)
        {
            return StatusCode((int)r.StatusCode);
        }

        var contentType = r.Content.Headers.ContentType?.ToString() ?? "application/octet-stream";
        if (!contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            return StatusCode(StatusCodes.Status415UnsupportedMediaType);
        }

        Response.Headers.CacheControl = "private, max-age=86400";
        var stream = await r.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return File(stream, contentType);
    }

    /// <summary>Configuration overview for the dashboard page (admins only), including the values set in .env.</summary>
    /// <returns>Status.</returns>
    [HttpGet("Status")]
    [Authorize(Policy = Policies.RequiresElevation)]
    public ActionResult<object> GetStatus()
    {
        _settings.Invalidate();
        var s = _settings.Current;
        return new
        {
            envFile = _settings.EnvFilePath,
            envFileExists = s.SourceFileExists,
            overriddenKeys = s.OverriddenKeys,
            overridden = s.OverriddenValues,
            enabled = s.Enabled,
            libraryButtons = s.LibraryButtons,
            adminOnly = s.AdminOnly,
            allowedUsers = s.AllowedUsers,
            timeoutSeconds = s.Timeout.TotalSeconds,
            warnings = s.Warnings,
            backends = s.Backends.Values.Select(b => new
            {
                key = b.Key,
                baseUrl = b.BaseUrl.ToString(),
                headers = b.Headers.Keys,
                search = new { method = b.Search.Method, path = b.Search.Path, hasBody = b.Search.Body is not null },
                resultsPath = b.ResultsPath,
                idPath = b.IdPath,
                title = b.TitleTemplate,
                subtitle = b.SubtitleTemplate,
                image = b.ImageTemplate,
                imageProxy = b.ImageProxy,
                layout = b.Layout,
                libraryTypes = b.LibraryTypes,
                tabs = b.Tabs.Select(t => new { key = t.TabKey, path = t.Search.Path, resultsPath = t.ResultsPath, actions = t.Actions.Select(a => a.Key) }),
                actions = b.Actions.Select(a => new
                {
                    key = a.Key,
                    label = a.Label.Default,
                    method = a.Request.Method,
                    path = a.Request.Path,
                    confirm = a.Confirm,
                    adminOnly = a.AdminOnly,
                }),
            }),
        };
    }

    private static bool IsAllowed(MediaQuerySettings s, CallerInfo caller)
    {
        if (s.AdminOnly && !caller.IsAdmin)
        {
            return false;
        }

        return s.AllowedUsers.Count == 0 || caller.IsAdmin || s.AllowedUsers.Contains(caller.UserName);
    }

    private ActionResult Asset(string name, string contentType)
    {
        var asset = WebAssets.Get(name);
        if (asset is null)
        {
            return NotFound();
        }

        var etag = "\"" + asset.Hash + "\"";
        Response.Headers.ETag = etag;
        Response.Headers.CacheControl = "no-cache";
        if (Request.Headers.IfNoneMatch.ToString() == etag)
        {
            return StatusCode(StatusCodes.Status304NotModified);
        }

        return File(asset.Bytes, contentType);
    }

    private CallerInfo? GetCaller()
    {
        var raw = User.FindFirstValue(UserIdClaim);
        if (!Guid.TryParse(raw, out var id))
        {
            return null;
        }

        var user = _userManager.GetUserById(id);
        if (user is null)
        {
            return null;
        }

        return new CallerInfo(id.ToString("N"), user.Username, User.IsInRole("Administrator"));
    }

    /// <summary>Body of the action endpoint.</summary>
    public sealed class ActionRequest
    {
        /// <summary>Gets or sets the result ids to act on.</summary>
        public IReadOnlyList<string>? Ids { get; set; }

        /// <summary>Gets or sets the UI language, for messages.</summary>
        public string? Lang { get; set; }

        /// <summary>Gets or sets the search tab the ids come from.</summary>
        public string? Tab { get; set; }
    }

    private sealed class HttpResponseMessageHolder : IDisposable
    {
        public HttpResponseMessageHolder(System.Net.Http.HttpResponseMessage response) => Response = response;

        public System.Net.Http.HttpResponseMessage Response { get; }

        public void Dispose() => Response.Dispose();
    }
}
