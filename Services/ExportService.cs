using Pixcii.Data;
using SixLabors.ImageSharp;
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
}
