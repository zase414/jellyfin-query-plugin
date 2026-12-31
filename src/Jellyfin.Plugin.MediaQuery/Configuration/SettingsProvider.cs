using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using MediaBrowser.Common.Configuration;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaQuery.Configuration;

/// <summary>
/// Loads <see cref="MediaQuerySettings"/> from the .env file and the process environment.
/// The file is re-read automatically when it changes, so no restart is needed after editing it.
/// Precedence: process environment (e.g. docker <c>env_file:</c>) over the .env file.
/// </summary>
public sealed class SettingsProvider
{
    /// <summary>Environment variable that overrides the location of the .env file.</summary>
    public const string EnvFileVariable = "MEDIAQUERY_ENV_FILE";

    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(2);

    private readonly ILogger<SettingsProvider> _logger;
    private readonly object _lock = new();
    private MediaQuerySettings? _current;
    private DateTime _lastWrite;
    private DateTime _lastCheck;

    /// <summary>Initializes a new instance of the <see cref="SettingsProvider"/> class.</summary>
    /// <param name="paths">Application paths.</param>
    /// <param name="logger">Logger.</param>
    public SettingsProvider(IApplicationPaths paths, ILogger<SettingsProvider> logger)
    {
        _logger = logger;
        var fromEnv = Environment.GetEnvironmentVariable(EnvFileVariable);
        EnvFilePath = string.IsNullOrWhiteSpace(fromEnv)
            ? Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.MediaQuery.env")
            : fromEnv;
    }

    /// <summary>Gets the path of the .env file.</summary>
    public string EnvFilePath { get; }

    /// <summary>Gets the current settings, reloading them if the file changed.</summary>
    public MediaQuerySettings Current
    {
        get
        {
            lock (_lock)
            {
                var now = DateTime.UtcNow;
                if (_current is not null && now - _lastCheck < CheckInterval)
                {
                    return _current;
                }

                _lastCheck = now;
                var lastWrite = File.Exists(EnvFilePath) ? File.GetLastWriteTimeUtc(EnvFilePath) : DateTime.MinValue;
                if (_current is null || lastWrite != _lastWrite)
                {
                    _lastWrite = lastWrite;
                    _current = Load(lastWrite != DateTime.MinValue);
                }

                return _current;
            }
        }
    }

    /// <summary>Forces a reload on next access.</summary>
    public void Invalidate()
    {
        lock (_lock)
        {
            _current = null;
        }
    }

    private MediaQuerySettings Load(bool exists)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (exists)
        {
            try
            {
                foreach (var (k, v) in EnvFile.Parse(File.ReadAllText(EnvFilePath)))
                {
                    values[k] = v;
                }
            }
            catch (IOException ex)
            {
                _logger.LogError(ex, "Media Query: cannot read {Path}", EnvFilePath);
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogError(ex, "Media Query: cannot read {Path}", EnvFilePath);
            }
        }

        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            if (e.Key is string k && k.StartsWith(MediaQuerySettings.Prefix, StringComparison.OrdinalIgnoreCase) && e.Value is string v)
            {
                values[k] = v;
            }
        }

        var settings = MediaQuerySettings.FromValues(values, EnvFilePath, exists);
        _logger.LogInformation(
            "Media Query: configuration loaded from {Path} (exists: {Exists}); backends: {Backends}",
            EnvFilePath,
            exists,
            string.Join(", ", settings.Backends.Keys));
        foreach (var w in settings.Warnings)
        {
            _logger.LogWarning("Media Query: {Warning}", w);
        }

        return settings;
    }
}
