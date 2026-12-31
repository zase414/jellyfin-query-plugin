using System;
using System.Collections.Generic;
using Jellyfin.Plugin.MediaQuery.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MediaQuery;

/// <summary>
/// Media Query plugin: search external music / media REST APIs from Jellyfin and run actions on the results.
/// All behaviour is configured through a .env file (see .env.example), not through the XML configuration.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>Plugin GUID. Never change it, Jellyfin keys installed plugins by it.</summary>
    public static readonly Guid PluginId = new("6b0d3a52-3f7e-4f63-9a3e-2c8f2f1f6a11");

    /// <summary>Initializes a new instance of the <see cref="Plugin"/> class.</summary>
    /// <param name="applicationPaths">Application paths.</param>
    /// <param name="xmlSerializer">XML serializer.</param>
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    /// <summary>Gets a counter incremented whenever the dashboard settings are saved.</summary>
    public static int ConfigurationVersion { get; private set; }

    /// <summary>Gets the running plugin instance.</summary>
    public static Plugin? Instance { get; private set; }

    /// <inheritdoc />
    public override string Name => "Media Query";

    /// <inheritdoc />
    public override Guid Id => PluginId;

    /// <inheritdoc />
    public override string Description =>
        "Search external music and media REST APIs from the library header and run configurable actions on the results.";

    /// <inheritdoc />
    public override void UpdateConfiguration(BasePluginConfiguration configuration)
    {
        base.UpdateConfiguration(configuration);
        ConfigurationVersion++;
    }

    /// <inheritdoc />
    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = "MediaQuery",
            DisplayName = "Media Query",
            EmbeddedResourcePath = "MediaQuery.configPage.html",
            EnableInMainMenu = true,
            MenuIcon = "travel_explore",
        };
    }
}
