using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediaQuery.Configuration;

/// <summary>One external REST API: "music", "movies" or "series".</summary>
public sealed class BackendSettings
{
    /// <summary>Gets the backend key: "music", "movies" or "series".</summary>
    public required string Key { get; init; }

    /// <summary>Gets the base URL; relative paths of the search / actions / images are resolved against it.</summary>
    public required Uri BaseUrl { get; init; }

    /// <summary>Gets headers sent with every request to this backend (search, actions, proxied images).</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>Gets the search request.</summary>
    public required RequestTemplate Search { get; init; }

    /// <summary>Gets the dot path to the result array in the search response ("" = the response is the array).</summary>
    public string ResultsPath { get; init; } = string.Empty;

    /// <summary>Gets the dot path of the id inside one result.</summary>
    public string IdPath { get; init; } = "id";

    /// <summary>Gets the display template for the title.</summary>
    public string TitleTemplate { get; init; } = "{title}";

    /// <summary>Gets the display template for the secondary line.</summary>
    public string SubtitleTemplate { get; init; } = string.Empty;

    /// <summary>Gets the display template for the small aside text (year, duration, ...).</summary>
    public string AsideTemplate { get; init; } = string.Empty;

    /// <summary>Gets the display template for the longer description.</summary>
    public string OverviewTemplate { get; init; } = string.Empty;

    /// <summary>Gets the template producing the image URL (absolute, or relative to the base URL).</summary>
    public string ImageTemplate { get; init; } = string.Empty;

    /// <summary>Gets a value indicating whether images are fetched by the Jellyfin server (with the backend headers).</summary>
    public bool ImageProxy { get; init; }

    /// <summary>Gets the results layout: "cards" or "list".</summary>
    public string Layout { get; init; } = "cards";

    /// <summary>Gets the card shape: "square", "portrait" or "backdrop".</summary>
    public string CardShape { get; init; } = "square";

    /// <summary>Gets the minimum query length.</summary>
    public int MinQueryLength { get; init; } = 2;

    /// <summary>Gets the maximum number of results shown ({limit} placeholder).</summary>
    public int MaxResults { get; init; } = 50;

    /// <summary>Gets a value indicating whether to search while typing (debounced) like the native search page.</summary>
    public bool LiveSearch { get; init; } = true;

    /// <summary>Gets the library collection types (Jellyfin CollectionType) whose header shows this backend's button.</summary>
    public IReadOnlyList<string> LibraryTypes { get; init; } = Array.Empty<string>();

    /// <summary>Gets the button label.</summary>
    public required LocalizedText ButtonLabel { get; init; }

    /// <summary>Gets the search screen title.</summary>
    public required LocalizedText Title { get; init; }

    /// <summary>Gets the Material icon name of the button.</summary>
    public string Icon { get; init; } = "travel_explore";

    /// <summary>Gets the actions in display order.</summary>
    public IReadOnlyList<ActionSettings> Actions { get; init; } = Array.Empty<ActionSettings>();

    /// <summary>Gets the action triggered by clicking a result (null = open the action menu).</summary>
    public string? DefaultAction { get; init; }

    /// <summary>Gets the minimum time between two searches (debounce while typing, throttle otherwise).</summary>
    public int SearchDelayMs { get; init; } = 1000;

    /// <summary>Gets the tab key when this is the search profile of one tab, otherwise null.</summary>
    public string? TabKey { get; init; }

    /// <summary>Gets the tab label (tab profiles only).</summary>
    public LocalizedText? TabLabel { get; init; }

    /// <summary>Gets the search tabs (e.g. Tracks / Albums). Empty = a single search without tabs.</summary>
    public IReadOnlyList<BackendSettings> Tabs { get; private set; } = Array.Empty<BackendSettings>();

    /// <summary>Gets the scope of cached results and image signatures.</summary>
    public string Scope => TabKey is null ? Key : Key + "/" + TabKey;

    /// <summary>Returns the search profile of a tab (null / unknown tab = the first tab or the backend itself).</summary>
    /// <param name="tab">Tab key.</param>
    /// <returns>Profile.</returns>
    public BackendSettings Profile(string? tab)
        => Tabs.FirstOrDefault(t => string.Equals(t.TabKey, tab, StringComparison.OrdinalIgnoreCase))
            ?? (Tabs.Count > 0 ? Tabs[0] : this);

    internal static BackendSettings? Read(MediaQuerySettings.Reader r, string key, List<string> warnings)
    {
        var backend = ReadCore(r, key, null, warnings);
        if (backend is null)
        {
            return null;
        }

        var p = key.ToUpperInvariant();
        var explicitTabs = r.Get(p + "_TABS") is not null;
        var tabKeys = explicitTabs ? r.List(p + "_TABS") : (key == "music" ? new[] { "tracks", "albums" } : Array.Empty<string>());
        var tabs = new List<BackendSettings>();
        foreach (var tabKey in tabKeys.Select(t => t.ToLowerInvariant()).Distinct())
        {
            if (!Regex.IsMatch(tabKey, "^[a-z0-9]+$"))
            {
                warnings.Add($"{MediaQuerySettings.Prefix}{p}_TABS: tab key '{tabKey}' may only contain letters and digits.");
                continue;
            }

            var tp = $"{p}_TAB_{tabKey.ToUpperInvariant()}";
            if (tabs.Count > 0 && r.Get(tp + "_SEARCH_PATH") is null && r.Get(tp + "_SEARCH_BODY") is null)
            {
                // Only the first tab may reuse the backend's own search; the others need their own.
                if (explicitTabs)
                {
                    warnings.Add($"{MediaQuerySettings.Prefix}{tp}_SEARCH_PATH is not set: the '{tabKey}' tab is hidden.");
                }

                continue;
            }

            var profile = ReadCore(r.Overlay(tp + "_", p + "_"), key, tabKey, warnings);
            if (profile is not null)
            {
                tabs.Add(profile);
            }
        }

        backend.Tabs = tabs.Count > 1 ? tabs : Array.Empty<BackendSettings>();
        return backend;
    }

    private static BackendSettings? ReadCore(MediaQuerySettings.Reader r, string key, string? tabKey, List<string> warnings)
    {
        var p = key.ToUpperInvariant();
        var isMusic = key == "music";
        var d = Defaults.For(key);
        var isAlbums = tabKey == "albums";

        var baseUrlRaw = r.Get(p + "_BASE_URL");
        if (!r.Bool(p + "_ENABLED", baseUrlRaw is not null))
        {
            return null;
        }

        if (baseUrlRaw is null || !Uri.TryCreate(baseUrlRaw.TrimEnd('/') + "/", UriKind.Absolute, out var baseUrl)
            || (baseUrl.Scheme != Uri.UriSchemeHttp && baseUrl.Scheme != Uri.UriSchemeHttps))
        {
            warnings.Add($"{MediaQuerySettings.Prefix}{p}_BASE_URL must be an absolute http(s) URL; the {key} backend is disabled.");
            return null;
        }

        var actions = new List<ActionSettings>();
        foreach (var actionKey in r.List(p + "_ACTIONS"))
        {
            if (!Regex.IsMatch(actionKey, "^[A-Za-z0-9]+$"))
            {
                warnings.Add($"{MediaQuerySettings.Prefix}{p}_ACTIONS: action key '{actionKey}' may only contain letters and digits.");
                continue;
            }

            if (actions.Any(a => string.Equals(a.Key, actionKey, StringComparison.OrdinalIgnoreCase)))
            {
                warnings.Add($"{MediaQuerySettings.Prefix}{p}_ACTIONS: duplicate action '{actionKey}'.");
                continue;
            }

            actions.Add(ActionSettings.Read(r, $"{p}_ACTION_{actionKey.ToUpperInvariant()}", actionKey.ToLowerInvariant()));
        }

        if (actions.Count == 0)
        {
            warnings.Add($"{MediaQuerySettings.Prefix}{p}_ACTIONS is empty: the {key} search works but offers no actions.");
        }

        var defaultAction = r.Get(p + "_DEFAULT_ACTION")?.ToLowerInvariant();
        if (defaultAction is not null && actions.All(a => a.Key != defaultAction))
        {
            warnings.Add($"{MediaQuerySettings.Prefix}{p}_DEFAULT_ACTION '{defaultAction}' is not listed in {MediaQuerySettings.Prefix}{p}_ACTIONS.");
            defaultAction = null;
        }

        var layout = r.Str(p + "_LAYOUT", isMusic && !isAlbums ? "list" : "cards").ToLowerInvariant();
        if (layout is not ("cards" or "list"))
        {
            warnings.Add($"{MediaQuerySettings.Prefix}{p}_LAYOUT must be 'cards' or 'list'.");
            layout = "cards";
        }

        var shape = r.Str(p + "_CARD_SHAPE", isMusic ? "square" : "portrait").ToLowerInvariant();
        if (shape is not ("square" or "portrait" or "backdrop"))
        {
            warnings.Add($"{MediaQuerySettings.Prefix}{p}_CARD_SHAPE must be square, portrait or backdrop.");
            shape = "square";
        }

        return new BackendSettings
        {
            Key = key,
            BaseUrl = baseUrl,
            Headers = r.Headers(p),
            Search = RequestTemplate.Read(r, p + "_SEARCH", "GET", "search?q={query}"),
            ResultsPath = r.Str(p + "_RESULTS_PATH", string.Empty),
            IdPath = r.Str(p + "_FIELD_ID", "id"),
            TitleTemplate = r.Str(p + "_FIELD_TITLE", "{title}"),
            SubtitleTemplate = r.Str(p + "_FIELD_SUBTITLE", string.Empty),
            AsideTemplate = r.Str(p + "_FIELD_ASIDE", string.Empty),
            OverviewTemplate = r.Str(p + "_FIELD_OVERVIEW", string.Empty),
            ImageTemplate = r.Str(p + "_FIELD_IMAGE", string.Empty),
            ImageProxy = r.Bool(p + "_IMAGE_PROXY", false),
            Layout = layout,
            CardShape = shape,
            MinQueryLength = Math.Clamp(r.Int(p + "_MIN_QUERY_LENGTH", 2), 1, 100),
            MaxResults = Math.Clamp(r.Int(p + "_MAX_RESULTS", 50), 1, 500),
            LiveSearch = r.Bool(p + "_LIVE_SEARCH", true),
            LibraryTypes = r.Get(p + "_LIBRARY_TYPES") is null
                ? new[] { d.LibraryType }
                : r.List(p + "_LIBRARY_TYPES").Select(t => t.ToLowerInvariant()).ToArray(),
            ButtonLabel = r.Localized(p + "_BUTTON_LABEL", d.LabelEn, d.LabelCs),
            Title = r.Localized(p + "_TITLE", d.LabelEn, d.LabelCs),
            Icon = r.Str(p + "_ICON", d.Icon),
            Actions = actions,
            DefaultAction = defaultAction,
            SearchDelayMs = Math.Clamp(r.Int(p + "_SEARCH_DELAY_MS", 1000), 0, 10000),
            TabKey = tabKey,
            TabLabel = tabKey is null ? null : r.Localized(
                p + "_LABEL",
                tabKey switch { "tracks" => "Tracks", "albums" => "Albums", "artists" => "Artists", _ => char.ToUpperInvariant(tabKey[0]) + tabKey[1..] },
                tabKey switch { "tracks" => "Skladby", "albums" => "Alba", "artists" => "Interpreti", _ => null }),
        };
    }
}

/// <summary>Built-in defaults of one backend.</summary>
/// <param name="LibraryType">Jellyfin collection type whose header shows the button.</param>
/// <param name="LabelEn">English button label / screen title.</param>
/// <param name="LabelCs">Czech button label / screen title.</param>
/// <param name="Icon">Material icon.</param>
public sealed record Defaults(string LibraryType, string LabelEn, string LabelCs, string Icon)
{
    /// <summary>Returns the defaults of a backend key.</summary>
    /// <param name="key">"music", "movies" or "series".</param>
    /// <returns>Defaults.</returns>
    public static Defaults For(string key) => key switch
    {
        "music" => new("music", "Find music", "Hledat hudbu", "library_music"),
        "series" => new("tvshows", "Find series", "Hledat seriály", "live_tv"),
        _ => new("movies", "Find movies", "Hledat filmy", "travel_explore"),
    };
}

/// <summary>A configurable action run on one result id.</summary>
public sealed class ActionSettings
{
    /// <summary>Gets the action key (lower case, from MEDIAQUERY_&lt;B&gt;_ACTIONS).</summary>
    public required string Key { get; init; }

    /// <summary>Gets the menu label.</summary>
    public required LocalizedText Label { get; init; }

    /// <summary>Gets the Material icon name.</summary>
    public string Icon { get; init; } = "bolt";

    /// <summary>Gets the HTTP request.</summary>
    public required RequestTemplate Request { get; init; }

    /// <summary>Gets a value indicating whether to ask for confirmation first.</summary>
    public bool Confirm { get; init; }

    /// <summary>Gets the confirmation text ({title} etc. are filled in).</summary>
    public required LocalizedText ConfirmText { get; init; }

    /// <summary>Gets the toast shown on success.</summary>
    public required LocalizedText SuccessMessage { get; init; }

    /// <summary>Gets an optional dot path to a message in the JSON response, shown instead of the success message.</summary>
    public string? ResultMessagePath { get; init; }

    /// <summary>Gets a value indicating whether only administrators can run it.</summary>
    public bool AdminOnly { get; init; }

    internal static ActionSettings Read(MediaQuerySettings.Reader r, string p, string key)
    {
        var pretty = char.ToUpperInvariant(key[0]) + key[1..];
        return new ActionSettings
        {
            Key = key,
            Label = r.Localized(p + "_LABEL", pretty, null),
            Icon = r.Str(p + "_ICON", "bolt"),
            Request = RequestTemplate.Read(r, p, "POST", string.Empty),
            Confirm = r.Bool(p + "_CONFIRM", false),
            ConfirmText = r.Localized(p + "_CONFIRM_TEXT"),
            SuccessMessage = r.Localized(p + "_SUCCESS_MESSAGE"),
            ResultMessagePath = r.Get(p + "_RESULT_MESSAGE_PATH"),
            AdminOnly = r.Bool(p + "_ADMIN_ONLY", false),
        };
    }
}

/// <summary>An HTTP request template: method, path (relative to the base URL or absolute), body, headers.</summary>
public sealed class RequestTemplate
{
    /// <summary>Gets the HTTP method.</summary>
    public required string Method { get; init; }

    /// <summary>Gets the path / URL template. Placeholder values are URL encoded.</summary>
    public required string Path { get; init; }

    /// <summary>Gets the body template. Placeholder values are JSON-escaped when the content type is JSON.</summary>
    public string? Body { get; init; }

    /// <summary>Gets the body content type.</summary>
    public string ContentType { get; init; } = "application/json";

    /// <summary>Gets extra headers for this request only.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    internal static RequestTemplate Read(MediaQuerySettings.Reader r, string p, string defaultMethod, string defaultPath)
    {
        var method = r.Str(p + "_METHOD", defaultMethod).ToUpperInvariant();
        if (method is not ("GET" or "POST" or "PUT" or "PATCH" or "DELETE"))
        {
            r.Warn($"{MediaQuerySettings.Prefix}{p}_METHOD: unsupported method '{method}', using {defaultMethod}.");
            method = defaultMethod;
        }

        var path = r.Str(p + "_PATH", defaultPath);
        if (string.IsNullOrEmpty(path) && defaultPath.Length == 0)
        {
            r.Warn($"{MediaQuerySettings.Prefix}{p}_PATH is not set; the request goes to the base URL.");
        }

        return new RequestTemplate
        {
            Method = method,
            Path = path,
            Body = r.Get(p + "_BODY"),
            ContentType = r.Str(p + "_CONTENT_TYPE", "application/json"),
            Headers = r.Headers(p),
        };
    }
}
