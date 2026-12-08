using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using WpfToolsMcp.Automation;

namespace WpfToolsMcp.McpServer.Tools;

/// <summary>
/// Adds the picture to the result of take_screenshot when the client asks for it with includeImage, so
/// that an agent sees it without access to the file. The file keeps the full size.
/// </summary>
internal static class ScreenshotImageFilter
{
    public const string ArgumentName = "includeImage";

    /// <summary>Clients scale larger pictures down themselves, and each pixel costs the agent context.</summary>
    private const int MaxEdge = 1280;

    public static McpRequestFilter<CallToolRequestParams, CallToolResult> CreateCallToolFilter() =>
        next => async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken).ConfigureAwait(false);
            if (context.Params is { Name: "take_screenshot", Arguments: { } arguments } &&
                arguments.TryGetValue(ArgumentName, out var include) && include.ValueKind == JsonValueKind.True &&
                result.IsError is not true &&
                result.StructuredContent is { ValueKind: JsonValueKind.Object } content &&
                content.TryGetProperty("path", out var path))
            {
                result.Content = [.. result.Content, CreateContent(ClientPathMap.Current.ToServer(path.GetString()!))];
            }

            return result;
        };

    /// <summary>Returns the picture, or a text that says why it is missing.</summary>
    internal static ContentBlock CreateContent(string path)
    {
        try
        {
            return CreateImage(path);
        }
        // GDI+ reports a file that is not a picture as OutOfMemoryException.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException or OutOfMemoryException)
        {
            return new TextContentBlock { Text = $"The result does not contain the picture, because the server could not read the screenshot file: {ex.Message}" };
        }
    }

    internal static ImageContentBlock CreateImage(string path)
    {
        using var original = Image.FromFile(path);
        var scale = Math.Min(1, (double)MaxEdge / Math.Max(original.Width, original.Height));
        using var scaled = new Bitmap(Math.Max(1, (int)(original.Width * scale)), Math.Max(1, (int)(original.Height * scale)));
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(original, 0, 0, scaled.Width, scaled.Height);
        }

        using var stream = new MemoryStream();
        scaled.Save(stream, ImageFormat.Png);
        return ImageContentBlock.FromBytes(stream.ToArray(), "image/png");
    }
}
