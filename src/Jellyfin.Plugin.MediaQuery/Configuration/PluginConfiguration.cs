using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.MediaQuery.Configuration;

/// <summary>
/// Intentionally empty: Media Query is configured exclusively through its .env file
/// (by default &lt;config&gt;/plugins/configurations/Jellyfin.Plugin.MediaQuery.env, or the path in MEDIAQUERY_ENV_FILE).
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
}
