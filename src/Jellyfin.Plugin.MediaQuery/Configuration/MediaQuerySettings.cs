using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Jellyfin.Plugin.MediaQuery.Configuration;

/// <summary>Whole plugin configuration, built from the .env file + process environment.</summary>
public sealed class MediaQuerySettings
{
    /// <summary>Prefix of every configuration key.</summary>
    public const string Prefix = "MEDIAQUERY_";

    /// <summary>Known backends, in display order: one per library kind (music, movies, TV series).</summary>
    public static readonly IReadOnlyList<string> BackendKeys = new[] { "music", "movies", "series" };

    /// <summary>Gets a value indicating whether the plugin is enabled at all.</summary>
    public bool Enabled { get; init; } = true;

    /// <summary>Gets a value indicating whether to show the buttons in the library header.</summary>
    public bool LibraryButtons { get; init; } = true;

    /// <summary>Gets a value indicating whether only administrators may use the plugin.</summary>
    public bool AdminOnly { get; init; }

    /// <summary>Gets Jellyfin user names allowed to use the plugin (empty = everybody).</summary>
    public IReadOnlySet<string> AllowedUsers { get; init; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Gets the HTTP timeout for backend calls.</summary>
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Gets the configured backends keyed by backend key.</summary>
    public IReadOnlyDictionary<string, BackendSettings> Backends { get; init; } = new Dictionary<string, BackendSettings>();

    /// <summary>Gets non fatal problems found while reading the configuration.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();

    /// <summary>Gets the file the configuration was read from.</summary>
    public string? SourceFile { get; init; }

    /// <summary>Gets the keys set by the .env file or the environment (they override the dashboard).</summary>
    public IReadOnlyCollection<string> OverriddenKeys => OverriddenValues.Keys.ToArray();

    /// <summary>Gets the values set by the .env file or the environment, by upper case key.</summary>
    public IReadOnlyDictionary<string, string> OverriddenValues { get; init; } = new Dictionary<string, string>();

    /// <summary>Gets a value indicating whether the source file exists.</summary>
    public bool SourceFileExists { get; init; }

    /// <summary>Builds the settings from raw key/value pairs.</summary>
    /// <param name="values">Raw values (keys are case insensitive).</param>
    /// <param name="sourceFile">Source file path, informational.</param>
    /// <param name="sourceFileExists">Whether the source file exists.</param>
    /// <param name="overridden">Values coming from the .env file / environment.</param>
    /// <returns>Settings.</returns>
    public static MediaQuerySettings FromValues(IReadOnlyDictionary<string, string> values, string? sourceFile, bool sourceFileExists, IReadOnlyDictionary<string, string>? overridden = null)
    {
        var warnings = new List<string>();
        var reader = new Reader(values, warnings);

        if (reader.Keys.Any(k => k.StartsWith("MEDIA_", StringComparison.Ordinal)))
        {
            warnings.Add($"{Prefix}MEDIA_* keys are no longer used: rename them to {Prefix}MOVIES_* and/or {Prefix}SERIES_*.");
        }

        var backends = new Dictionary<string, BackendSettings>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in BackendKeys)
        {
            var backend = BackendSettings.Read(reader, key, warnings);
            if (backend is not null)
            {
                backends[key] = backend;
            }
        }

        if (backends.Count == 0)
        {
            warnings.Add($"No backend is configured: set {Prefix}MUSIC_BASE_URL, {Prefix}MOVIES_BASE_URL or {Prefix}SERIES_BASE_URL. Library buttons appear only for configured backends.");
        }

        return new MediaQuerySettings
        {
            Enabled = reader.Bool("ENABLED", true),
            LibraryButtons = reader.Bool("LIBRARY_BUTTONS", true),
            AdminOnly = reader.Bool("ADMIN_ONLY", false),
            AllowedUsers = new HashSet<string>(reader.List("ALLOWED_USERS"), StringComparer.OrdinalIgnoreCase),
            Timeout = TimeSpan.FromSeconds(Math.Clamp(reader.Int("TIMEOUT_SECONDS", 15), 1, 300)),
            Backends = backends,
            Warnings = warnings.Distinct().ToList(),
            SourceFile = sourceFile,
            SourceFileExists = sourceFileExists,
            OverriddenValues = overridden ?? new Dictionary<string, string>(),
        };
    }

    /// <summary>Typed accessor over the raw values. Keys are given without the MEDIAQUERY_ prefix.</summary>
    internal sealed class Reader
    {
        private readonly IReadOnlyDictionary<string, string> _values;
        private readonly List<string> _warnings;

        public Reader(IReadOnlyDictionary<string, string> values, List<string> warnings)
        {
            _values = values;
            _warnings = warnings;
        }

        public IEnumerable<string> Keys => _values.Keys
            .Where(k => k.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
            .Select(k => k[Prefix.Length..].ToUpperInvariant());

        public string? Get(string key)
            => _values.TryGetValue(Prefix + key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;

        public string Str(string key, string fallback) => Get(key) ?? fallback;

        public bool Bool(string key, bool fallback)
        {
            var v = Get(key);
            if (v is null)
            {
                return fallback;
            }

            switch (v.Trim().ToLowerInvariant())
            {
                case "1": case "true": case "yes": case "on": return true;
                case "0": case "false": case "no": case "off": return false;
                default:
                    _warnings.Add($"{Prefix}{key}: '{v}' is not a boolean, using {fallback}.");
                    return fallback;
            }
        }

        public int Int(string key, int fallback)
        {
            var v = Get(key);
            if (v is null)
            {
                return fallback;
            }

            if (int.TryParse(v.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var i))
            {
                return i;
            }

            _warnings.Add($"{Prefix}{key}: '{v}' is not a number, using {fallback}.");
            return fallback;
        }

        public IReadOnlyList<string> List(string key)
            => (Get(key) ?? string.Empty)
                .Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        /// <summary>
        /// Reads a localizable value: KEY (default) plus KEY_EN, KEY_CS, ... (any two letter suffix).
        /// </summary>
        public LocalizedText Localized(string key, string? fallbackEn = null, string? fallbackCs = null)
        {
            var texts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (fallbackEn is not null)
            {
                texts["en"] = fallbackEn;
            }

            if (fallbackCs is not null)
            {
                texts["cs"] = fallbackCs;
            }

            var hasDefault = Get(key) is not null;
            if (hasDefault)
            {
                // An explicit default replaces the built-in translations so admins are never surprised.
                texts.Clear();
            }

            foreach (var k in Keys)
            {
                if (k.Length == key.Length + 3 && k.StartsWith(key + "_", StringComparison.OrdinalIgnoreCase))
                {
                    var lang = k[^2..].ToLowerInvariant();
                    var v = Get(k);
                    if (v is not null && char.IsLetter(lang[0]) && char.IsLetter(lang[1]))
                    {
                        texts[lang] = v;
                    }
                }
            }

            return new LocalizedText(Get(key) ?? (texts.TryGetValue("en", out var en) ? en : fallbackEn), texts);
        }

        /// <summary>Reads KEY_HEADER_&lt;NAME&gt;=value pairs. Underscores in NAME become dashes.</summary>
        public IReadOnlyDictionary<string, string> Headers(string key)
        {
            var prefix = key + "_HEADER_";
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var k in Keys)
            {
                if (k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && k.Length > prefix.Length)
                {
                    var name = HeaderName(k[prefix.Length..]);
                    var v = Get(k);
                    if (v is not null)
                    {
                        headers[name] = v;
                    }
                }
            }

            return headers;
        }

        public void Warn(string message) => _warnings.Add(message);

        /// <summary>
        /// Returns a reader where every key under <paramref name="from"/> also answers for the same key under
        /// <paramref name="to"/>, e.g. MUSIC_TAB_ALBUMS_SEARCH_PATH wins over MUSIC_SEARCH_PATH. Prefixes without MEDIAQUERY_.
        /// </summary>
        public Reader Overlay(string from, string to)
        {
            var values = new Dictionary<string, string>(_values.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in _values)
            {
                values[k] = v;
            }

            foreach (var (k, v) in _values)
            {
                if (k.StartsWith(Prefix + from, StringComparison.OrdinalIgnoreCase))
                {
                    values[Prefix + to + k[(Prefix.Length + from.Length)..]] = v;
                }
            }

            return new Reader(values, _warnings);
        }

        private static string HeaderName(string raw)
            => string.Join('-', raw.Split('_', StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Length == 0 ? p : char.ToUpperInvariant(p[0]) + p[1..].ToLowerInvariant()));
    }
}

/// <summary>A text with optional per-language variants.</summary>
/// <param name="Default">Default text (used when the user's language is missing).</param>
/// <param name="Translations">Per two-letter language.</param>
public sealed record LocalizedText(string? Default, IReadOnlyDictionary<string, string> Translations)
{
    /// <summary>Gets a value indicating whether anything is set.</summary>
    public bool IsEmpty => Default is null && Translations.Count == 0;

    /// <summary>Returns the map sent to the web client: language → text, plus "" for the default.</summary>
    /// <returns>Dictionary.</returns>
    public Dictionary<string, string> ToClient()
    {
        var d = new Dictionary<string, string>(Translations, StringComparer.OrdinalIgnoreCase);
        if (Default is not null)
        {
            d[string.Empty] = Default;
        }

        return d;
    }

    /// <summary>Resolves the text for a language.</summary>
    /// <param name="lang">Two letter language.</param>
    /// <returns>The text or null.</returns>
    public string? For(string? lang)
    {
        if (lang is not null && lang.Length >= 2 && Translations.TryGetValue(lang[..2], out var t))
        {
            return t;
        }

        return Default ?? (Translations.TryGetValue("en", out var en) ? en : Translations.Values.FirstOrDefault());
    }
}
