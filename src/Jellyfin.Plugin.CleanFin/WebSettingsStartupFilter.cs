using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Plugin.CleanFin;

public sealed class WebSettingsStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use(Inject);
        next(app);
    };

    private static async Task Inject(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path.Value ?? "";
        var webDirectory = path.EndsWith("/web/", StringComparison.OrdinalIgnoreCase);
        var webIndex = path.EndsWith("/web/index.html", StringComparison.OrdinalIgnoreCase);
        var webRoot = path.EndsWith("/web", StringComparison.OrdinalIgnoreCase);
        if (!(webDirectory || webIndex || webRoot) || !HttpMethods.IsGet(context.Request.Method))
        {
            await next(context);
            return;
        }

        foreach (var header in new[] { "Range", "If-Range", "If-None-Match", "If-Modified-Since", "Accept-Encoding" })
            context.Request.Headers.Remove(header);
        var response = context.Response;
        var output = response.Body;
        using var buffer = new MemoryStream();
        response.Body = buffer;
        try { await next(context); }
        finally { response.Body = output; }

        buffer.Position = 0;
        if (response.StatusCode == StatusCodes.Status200OK && !response.HasStarted
            && response.ContentType?.StartsWith("text/html", StringComparison.OrdinalIgnoreCase) == true
            && !response.Headers.ContainsKey("Content-Encoding"))
        {
            using var reader = new StreamReader(buffer, Encoding.UTF8, leaveOpen: true);
            var html = await reader.ReadToEndAsync(context.RequestAborted);
            var end = html.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            if (end >= 0 && !html.Contains("CleanFin/Web/client.js", StringComparison.Ordinal))
            {
                var version = typeof(WebSettingsStartupFilter).Assembly.GetName().Version;
                var script = (webRoot ? "./" : "../") + $"CleanFin/Web/client.js?v={version}";
                var bytes = Encoding.UTF8.GetBytes(html.Insert(end, $"<script defer src=\"{script}\"></script>"));
                response.ContentLength = bytes.Length;
                response.Headers.Remove("Accept-Ranges");
                response.Headers.Remove("ETag");
                response.Headers.Remove("Last-Modified");
                response.Headers.CacheControl = "no-cache";
                await output.WriteAsync(bytes, context.RequestAborted);
                return;
            }
            buffer.Position = 0;
        }
        await buffer.CopyToAsync(output, context.RequestAborted);
    }
}
