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
/// Adds the picture to the result of take_screenshot or take_screenshot_sequence when the client asks for it
/// with includeImage, so that an agent sees it without access to the file. The file keeps the full size.
/// </summary>
internal static class ScreenshotImageFilter
{
    public const string ArgumentName = "includeImage";

    public const string SequenceDescription =
        "Also return the frames, so that you see them without the files. A long sequence returns 12 frames at equal steps, each at most 640 pixels wide or high";

    /// <summary>Clients scale larger pictures down themselves, and each pixel costs the agent context.</summary>
    private const int MaxEdge = 1280;

    private const int MaxSequenceEdge = 640;

    private const int MaxSequenceFrames = 12;

    public static McpRequestFilter<CallToolRequestParams, CallToolResult> CreateCallToolFilter() =>
        next => async (context, cancellationToken) =>
        {
            var result = await next(context, cancellationToken).ConfigureAwait(false);
            if (context.Params is not { Arguments: { } arguments } call ||
                !arguments.TryGetValue(ArgumentName, out var include) || include.ValueKind != JsonValueKind.True ||
                result.IsError is true ||
                result.StructuredContent is not { ValueKind: JsonValueKind.Object } content)
            {
                return result;
            }

            if (call.Name == "take_screenshot" && content.TryGetProperty("path", out var path))
            {
                result.Content = [.. result.Content, .. CreateContent(ClientPathMap.Current.ToServer(path.GetString()!))];
            }
            else if (call.Name == "take_screenshot_sequence" && content.TryGetProperty("manifestPath", out var manifest))
            {
                result.Content = [.. result.Content, .. CreateSequenceContent(ClientPathMap.Current.ToServer(manifest.GetString()!))];
            }

            return result;
        };

    /// <summary>Returns a label and a picture for each frame, or a text that says why they are missing.</summary>
    internal static IEnumerable<ContentBlock> CreateSequenceContent(string manifestPath)
    {
        List<(int Index, long ElapsedMs, string Path)> frames;
        try
        {
            using var manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
            frames = manifest.RootElement.GetProperty("frames").EnumerateArray()
                .Select(frame => (
                    frame.GetProperty("index").GetInt32(),
                    frame.GetProperty("elapsedMs").GetInt64(),
                    frame.GetProperty("path").GetString()!))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [new TextContentBlock { Text = $"The result does not contain the frames, because the server could not read the manifest: {ex.Message}" }];
        }

        var shown = frames.Count <= MaxSequenceFrames
            ? frames
            : Enumerable.Range(0, MaxSequenceFrames)
                .Select(i => frames[(int)Math.Round(i * (frames.Count - 1) / (double)(MaxSequenceFrames - 1))])
                .ToList();
        return shown.SelectMany(frame => new ContentBlock[] { new TextContentBlock { Text = $"Frame {frame.Index}, {frame.ElapsedMs} ms:" } }
            // The manifest has the paths of the client.
            .Concat(CreateContent(ClientPathMap.Current.ToServer(frame.Path), MaxSequenceEdge)));
    }

    /// <summary>
    /// Returns the picture, or a text that says why it is missing. A smaller picture comes after a text with the
    /// scale, because points in the picture are not the points of the screenshot, which other tools use.
    /// </summary>
    internal static IReadOnlyList<ContentBlock> CreateContent(string path, int maxEdge = MaxEdge)
    {
        try
        {
            var (image, width, height, originalWidth, originalHeight) = CreateImage(path, maxEdge);
            if (width == originalWidth && height == originalHeight)
            {
                return [image];
            }

            // The longest edge decides the scale. The other edge is rounded to whole pixels.
            var factor = (double)Math.Max(originalWidth, originalHeight) / Math.Max(width, height);
            return
            [
                new TextContentBlock
                {
                    Text = string.Create(
                        System.Globalization.CultureInfo.InvariantCulture,
                        $"The picture is {width}x{height} pixels, scaled down from the {originalWidth}x{originalHeight} screenshot. Multiply a point in the picture by {factor:0.###} to get the point in the screenshot.")
                },
                image
            ];
        }
        // GDI+ reports a file that is not a picture as OutOfMemoryException.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ExternalException or ArgumentException or OutOfMemoryException)
        {
            return [new TextContentBlock { Text = $"The result does not contain the picture, because the server could not read the screenshot file: {ex.Message}" }];
        }
    }

    internal static (ImageContentBlock Image, int Width, int Height, int OriginalWidth, int OriginalHeight) CreateImage(string path, int maxEdge = MaxEdge)
    {
        using var original = Image.FromFile(path);
        var scale = Math.Min(1, (double)maxEdge / Math.Max(original.Width, original.Height));
        using var scaled = new Bitmap(Math.Max(1, (int)(original.Width * scale)), Math.Max(1, (int)(original.Height * scale)));
        using (var graphics = Graphics.FromImage(scaled))
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.DrawImage(original, 0, 0, scaled.Width, scaled.Height);
        }

        using var stream = new MemoryStream();
        scaled.Save(stream, ImageFormat.Png);
        return (ImageContentBlock.FromBytes(stream.ToArray(), "image/png"), scaled.Width, scaled.Height, original.Width, original.Height);
    }
}
