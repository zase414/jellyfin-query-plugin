using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Jellyfin.Plugin.MediaQuery.Backend;

/// <summary>How placeholder values are escaped when they are substituted.</summary>
public enum TemplateEscaping
{
    /// <summary>Inserted as is.</summary>
    None,

    /// <summary>URL encoded (paths, query strings).</summary>
    Url,

    /// <summary>JSON string-escaped, without the surrounding quotes (JSON bodies).</summary>
    Json,
}

/// <summary>
/// <c>{placeholder}</c> templating. A placeholder is a variable name (id, query, user, ...) or a dot path
/// into the JSON of a search result: <c>{title}</c>, <c>{artist.name}</c>, <c>{images.0.url}</c>,
/// <c>{genres[*]}</c> or <c>{artists[*].name}</c> (all values, joined with ", ").
/// JSON braces such as <c>{"id": "{id}"}</c> are left alone because placeholders cannot contain quotes or spaces.
/// </summary>
public static partial class Template
{
    /// <summary>Renders a template.</summary>
    /// <param name="template">Template text.</param>
    /// <param name="variables">Named variables; looked up first.</param>
    /// <param name="item">Optional JSON element for dot paths (also reachable as item.&lt;path&gt;).</param>
    /// <param name="escaping">Escaping applied to each substituted value.</param>
    /// <returns>Rendered text.</returns>
    public static string Render(string template, IReadOnlyDictionary<string, string>? variables, JsonElement? item, TemplateEscaping escaping)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        return PlaceholderRegex().Replace(template, m =>
        {
            var name = m.Groups[1].Value;
            string? value = null;
            if (variables is not null && variables.TryGetValue(name, out var v))
            {
                value = v;
            }
            else if (item is { } element)
            {
                var path = name.StartsWith("item.", StringComparison.Ordinal) ? name[5..] : name;
                value = JsonPath.SelectString(element, path);
            }

            value ??= string.Empty;
            return escaping switch
            {
                TemplateEscaping.Url => Uri.EscapeDataString(value),
                TemplateEscaping.Json => JsonEncode(value),
                _ => value,
            };
        });
    }

    /// <summary>Renders a display template and tidies dangling separators left by empty values.</summary>
    /// <param name="template">Template.</param>
    /// <param name="item">Search result.</param>
    /// <returns>Text, trimmed.</returns>
    public static string RenderDisplay(string template, JsonElement item)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        var text = Render(template, null, item, TemplateEscaping.None);

        // "Artist ·  · 2001" → "Artist · 2001", and strip separators at both ends.
        text = SeparatorRunRegex().Replace(text, "$1");
        text = EdgeSeparatorRegex().Replace(text.Trim(), string.Empty);
        return text.Trim();
    }

    private static string JsonEncode(string value)
    {
        var encoded = JsonSerializer.Serialize(value);
        return encoded[1..^1];
    }

    [GeneratedRegex(@"\{([A-Za-z_][A-Za-z0-9_\-]*(?:\.[A-Za-z0-9_\-]+|\[\*\])*)\}")]
    private static partial Regex PlaceholderRegex();

    [GeneratedRegex(@"(\s[·\-–—|/]\s)(?:\s*[·\-–—|/]\s)+")]
    private static partial Regex SeparatorRunRegex();

    [GeneratedRegex(@"^[·\-–—|/,]\s+|\s+[·\-–—|/,]$")]
    private static partial Regex EdgeSeparatorRegex();
}

/// <summary>Tiny dot-path selector over <see cref="JsonElement"/>.</summary>
public static class JsonPath
{
    /// <summary>Selects all elements matching a path such as <c>data.items</c>, <c>artists[*].name</c> or <c>images.0</c>.</summary>
    /// <param name="root">Root element.</param>
    /// <param name="path">Path ("" selects the root).</param>
    /// <returns>Matches.</returns>
    public static IEnumerable<JsonElement> Select(JsonElement root, string path)
    {
        IEnumerable<JsonElement> current = new[] { root };
        if (string.IsNullOrWhiteSpace(path))
        {
            return current;
        }

        foreach (var rawSegment in path.Replace("[*]", ".*", StringComparison.Ordinal).Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var segment = rawSegment;
            current = current.SelectMany(e => Step(e, segment)).ToList();
        }

        return current;
    }

    /// <summary>Selects a path and renders it as text (arrays joined with ", ").</summary>
    /// <param name="root">Root element.</param>
    /// <param name="path">Path.</param>
    /// <returns>Text or null when nothing matched.</returns>
    public static string? SelectString(JsonElement root, string path)
    {
        var parts = Select(root, path)
            .SelectMany(e => e.ValueKind == JsonValueKind.Array ? (IEnumerable<JsonElement>)e.EnumerateArray() : new[] { e })
            .Select(ToText)
            .Where(s => !string.IsNullOrEmpty(s))
            .ToList();
        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <summary>Converts a scalar to text.</summary>
    /// <param name="e">Element.</param>
    /// <returns>Text.</returns>
    public static string? ToText(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out var l) ? l.ToString(CultureInfo.InvariantCulture) : e.GetDouble().ToString(CultureInfo.InvariantCulture),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => null,
    };

    private static IEnumerable<JsonElement> Step(JsonElement e, string segment)
    {
        if (segment == "*")
        {
            if (e.ValueKind == JsonValueKind.Array)
            {
                return e.EnumerateArray().ToList();
            }

            if (e.ValueKind == JsonValueKind.Object)
            {
                return e.EnumerateObject().Select(p => p.Value).ToList();
            }

            return Array.Empty<JsonElement>();
        }

        if (e.ValueKind == JsonValueKind.Object)
        {
            if (e.TryGetProperty(segment, out var child))
            {
                return new[] { child };
            }

            // Case-insensitive fallback.
            foreach (var p in e.EnumerateObject())
            {
                if (string.Equals(p.Name, segment, StringComparison.OrdinalIgnoreCase))
                {
                    return new[] { p.Value };
                }
            }

            return Array.Empty<JsonElement>();
        }

        if (e.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return index < e.GetArrayLength() ? new[] { e[index] } : Array.Empty<JsonElement>();
        }

        return Array.Empty<JsonElement>();
    }
}
