using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MediaQuery.Web;

/// <summary>
/// Adds the Media Query script to the web client's index.html as it is served.
/// Nothing on disk is modified, so web client updates and plugin removal leave no traces.
/// </summary>
public sealed class IndexHtmlInjectionStartupFilter : IStartupFilter
{
    /// <inheritdoc />
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
        => app =>
        {
            app.UseMiddleware<IndexHtmlInjectionMiddleware>();
            next(app);
        };
}

/// <summary>Rewrites responses for /web/ and /web/index.html.</summary>
public sealed class IndexHtmlInjectionMiddleware
{
    private const string Marker = "data-mediaquery";

    private readonly RequestDelegate _next;
    private readonly ILogger<IndexHtmlInjectionMiddleware> _logger;

    /// <summary>Initializes a new instance of the <see cref="IndexHtmlInjectionMiddleware"/> class.</summary>
    /// <param name="next">Next middleware.</param>
    /// <param name="logger">Logger.</param>
    public IndexHtmlInjectionMiddleware(RequestDelegate next, ILogger<IndexHtmlInjectionMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    /// <summary>Handles a request.</summary>
    /// <param name="context">HTTP context.</param>
    /// <returns>Task.</returns>
    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path.Value ?? string.Empty;
        if (!HttpMethods.IsGet(context.Request.Method) || !IsIndexPath(path))
        {
            await _next(context).ConfigureAwait(false);
            return;
        }

        // Get the plain, complete document: no compression, no 304.
        context.Request.Headers.Remove("Accept-Encoding");
        context.Request.Headers.Remove("If-None-Match");
        context.Request.Headers.Remove("If-Modified-Since");

        var originalBody = context.Response.Body;
        using var buffer = new MemoryStream();
        context.Response.Body = buffer;
        try
        {
            await _next(context).ConfigureAwait(false);
        }
        finally
        {
            context.Response.Body = originalBody;
        }

        buffer.Position = 0;
        var isHtml = context.Response.StatusCode == StatusCodes.Status200OK
            && (context.Response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) ?? false)
            && string.IsNullOrEmpty(context.Response.Headers.ContentEncoding);

        if (!isHtml)
        {
            await buffer.CopyToAsync(originalBody).ConfigureAwait(false);
            return;
        }

        var html = Encoding.UTF8.GetString(buffer.ToArray());
        if (!html.Contains(Marker, StringComparison.Ordinal))
        {
            var js = WebAssets.Get("mediaquery.js")?.Hash ?? "0";
            var css = WebAssets.Get("mediaquery.css")?.Hash ?? "0";

            // Relative URLs: index.html lives at <base>/web/, the plugin API at <base>/MediaQuery/.
            var tags = $"<link rel=\"stylesheet\" href=\"../MediaQuery/mediaquery.css?v={css}\" {Marker}>"
                + $"<script defer src=\"../MediaQuery/mediaquery.js?v={js}\" {Marker}></script>";
            var idx = html.LastIndexOf("</head>", StringComparison.OrdinalIgnoreCase);
            html = idx >= 0 ? html.Insert(idx, tags) : html + tags;
            _logger.LogDebug("Media Query: injected client script into {Path}", path);
        }

        var bytes = Encoding.UTF8.GetBytes(html);
        context.Response.ContentLength = bytes.Length;
        context.Response.Headers.Remove("ETag");
        context.Response.Headers.Remove("Last-Modified");
        context.Response.Headers.CacheControl = "no-cache";
        await originalBody.WriteAsync(bytes).ConfigureAwait(false);
    }

    private static bool IsIndexPath(string path)
        => path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase)
           || path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase)
           || path.Equals("/web", StringComparison.OrdinalIgnoreCase);
}
