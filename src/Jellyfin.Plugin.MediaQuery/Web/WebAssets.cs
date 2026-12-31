using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;

namespace Jellyfin.Plugin.MediaQuery.Web;

/// <summary>Embedded web assets (script, stylesheet), loaded once.</summary>
public static class WebAssets
{
    private static readonly ConcurrentDictionary<string, Asset?> Cache = new(StringComparer.Ordinal);

    /// <summary>Gets an embedded asset by file name.</summary>
    /// <param name="name">File name, e.g. mediaquery.js.</param>
    /// <returns>The asset or null.</returns>
    public static Asset? Get(string name) => Cache.GetOrAdd(name, static n =>
    {
        using var stream = typeof(WebAssets).Assembly.GetManifestResourceStream("MediaQuery." + n);
        if (stream is null)
        {
            return null;
        }

        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        var bytes = ms.ToArray();
        return new Asset(bytes, Convert.ToHexString(SHA256.HashData(bytes).AsSpan(0, 8)).ToLowerInvariant());
    });

    /// <summary>An embedded file.</summary>
    /// <param name="Bytes">Content.</param>
    /// <param name="Hash">Short content hash, used for cache busting.</param>
    public sealed record Asset(byte[] Bytes, string Hash);
}
