using System;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.MediaQuery.Configuration;

/// <summary>
/// Settings edited in the dashboard. They use the same MEDIAQUERY_* keys as the .env file;
/// any key present in the .env file or the process environment overrides the value stored here.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the key/value pairs saved from the dashboard.</summary>
    public ConfigEntry[] Entries { get; set; } = Array.Empty<ConfigEntry>();
}

/// <summary>One MEDIAQUERY_* setting.</summary>
public class ConfigEntry
{
    /// <summary>Gets or sets the key, e.g. MEDIAQUERY_MUSIC_BASE_URL.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Gets or sets the value.</summary>
    public string Value { get; set; } = string.Empty;
}
