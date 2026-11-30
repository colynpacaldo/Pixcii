using Pixcii.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Jpeg;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace Pixcii.Services;

public sealed class ExportService
{
    public async Task<byte[]> ExportPixelPngAsync(
        string[,] hexGrid,
        int pixelScale = 4,
        string? backgroundHex = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(hexGrid);

        var height = hexGrid.GetLength(0);
        var width = hexGrid.GetLength(1);
        if (width == 0 || height == 0)
        {
            throw new ArgumentException("The pixel canvas is empty.", nameof(hexGrid));
        }

        var scale = Math.Clamp(pixelScale, 1, 16);
        var background = string.IsNullOrWhiteSpace(backgroundHex)
            ? new Rgba32(0, 0, 0, 0)
            : MediaConversionService.ParseHexColor(backgroundHex);

        using var image = new Image<Rgba32>(width, height, background);
        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < height; y++)
            {
                ct.ThrowIfCancellationRequested();
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < width; x++)
                {
                    if (!string.IsNullOrWhiteSpace(hexGrid[y, x]))
                    {
                        row[x] = MediaConversionService.ParseHexColor(hexGrid[y, x]);
                    }
                }
            }
        });

        if (scale > 1)
        {
            image.Mutate(context => context.Resize(new ResizeOptions
            {
                Size = new Size(width * scale, height * scale),
                Mode = ResizeMode.Stretch,
                Sampler = KnownResamplers.NearestNeighbor
            }));
        }

        await using var stream = new MemoryStream();
        await image.SaveAsPngAsync(stream, ct);
        return stream.ToArray();
    }

    public async Task<byte[]> ExportPixelImageAsync(
        string[,] hexGrid,
        int pixelScale,
        string format,
        CancellationToken ct = default)
    {
        var background = string.Equals(format, "jpg", StringComparison.OrdinalIgnoreCase)
            ? "#141414"
            : null;
        var pngBytes = await ExportPixelPngAsync(hexGrid, pixelScale, background, ct);
        if (string.Equals(format, "png", StringComparison.OrdinalIgnoreCase))
        {
            return pngBytes;
        }

        using var image = Image.Load<Rgba32>(pngBytes);
        await using var stream = new MemoryStream();
        if (string.Equals(format, "jpg", StringComparison.OrdinalIgnoreCase))
        {
            await image.SaveAsJpegAsync(stream, new JpegEncoder { Quality = 90 }, ct);
        }
        else if (string.Equals(format, "webp", StringComparison.OrdinalIgnoreCase))
        {
            await image.SaveAsWebpAsync(stream, new WebpEncoder { Quality = 90 }, ct);
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(format), format, "Choose PNG, JPG, or WebP.");
        }

        return stream.ToArray();
    }
}
