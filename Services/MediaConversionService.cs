using System.Globalization;
using System.Net;
using System.Text;
using Pixcii.Data;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;
using SixLabors.ImageSharp.Processing.Processors.Transforms;

namespace Pixcii.Services;

/// <summary>
/// Pure C# image-processing engine backed by SixLabors.ImageSharp.
/// Converts uploaded raster images (PNG/JPG/WebP) into colored ASCII art
/// and palette-quantized pixel art with zero UI framework dependencies.
/// </summary>
public sealed class MediaConversionService
{
    private const double DefaultFontAspectRatio = 0.5;
    private const int DefaultMinPreviewDimension = 256;

    // -------------------------------------------------------------------------
    // 1. Image-to-ASCII Pipeline
    // -------------------------------------------------------------------------

    /// <summary>
    /// Converts raw image bytes (PNG/JPG/WebP) into monochrome, Matrix-green, or full-color ASCII art.
    /// </summary>
    public Task<AsciiResult> ConvertToAsciiAsync(
        byte[] imageBytes,
        int targetWidth = 80,
        string characterRamp = AsciiRamps.Standard,
        bool invertBrightness = false,
        AsciiColorMode colorMode = AsciiColorMode.FullColorHtml,
        double fontAspectRatio = DefaultFontAspectRatio,
        float brightness = 1.0f,
        float contrast = 1.0f,
        bool lightBackground = false,
        bool edgeAware = false,
        string? customColor = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Image byte buffer cannot be empty.", nameof(imageBytes));
        }

        using var stream = new MemoryStream(imageBytes, writable: false);
        return ConvertToAsciiAsync(
            stream,
            targetWidth,
            characterRamp,
            invertBrightness,
            colorMode,
            fontAspectRatio,
            brightness,
            contrast,
            lightBackground,
            edgeAware,
            customColor,
            ct);
    }

    /// <summary>
    /// Converts an uploaded image stream (PNG/JPG/WebP) into monochrome, Matrix-green, or full-color ASCII art.
    /// </summary>
    public async Task<AsciiResult> ConvertToAsciiAsync(
        Stream imageStream,
        int targetWidth = 80,
        string characterRamp = AsciiRamps.Standard,
        bool invertBrightness = false,
        AsciiColorMode colorMode = AsciiColorMode.FullColorHtml,
        double fontAspectRatio = DefaultFontAspectRatio,
        float brightness = 1.0f,
        float contrast = 1.0f,
        bool lightBackground = false,
        bool edgeAware = false,
        string? customColor = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(imageStream);

        if (string.IsNullOrEmpty(characterRamp))
        {
            throw new ArgumentException("Character ramp must contain at least one character.", nameof(characterRamp));
        }

        var clampedWidth = Math.Clamp(targetWidth, 1, 512);
        var clampedBrightness = Math.Clamp(brightness, 0.1f, 3.0f);
        var clampedContrast = Math.Clamp(contrast, 0.1f, 3.0f);
        var effectiveInvert = invertBrightness ^ lightBackground;

        using var image = await Image.LoadAsync<Rgba32>(imageStream, ct);
        var targetHeight = CalculateAspectAdjustedHeight(image.Width, image.Height, clampedWidth, fontAspectRatio);

        // Downsample using Box resampling and apply tonal adjustments before luminance sampling.
        image.Mutate(ctx =>
        {
            ctx.Resize(new ResizeOptions
            {
                Size = new Size(clampedWidth, targetHeight),
                Mode = ResizeMode.Stretch,
                Sampler = KnownResamplers.Box
            });

            if (Math.Abs(clampedBrightness - 1.0f) > 0.001f)
            {
                ctx.Brightness(clampedBrightness);
            }

            if (Math.Abs(clampedContrast - 1.0f) > 0.001f)
            {
                ctx.Contrast(clampedContrast);
            }
        });

        var grid = new AsciiCell[targetHeight, clampedWidth];
        var luminanceGrid = new double[targetHeight, clampedWidth];

        image.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < accessor.Height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < accessor.Width; x++)
                {
                    var pixel = row[x];
                    var (glyph, hexColor, lum) = ConvertPixelToAsciiCell(
                        pixel,
                        characterRamp,
                        effectiveInvert,
                        colorMode,
                        lightBackground,
                        customColor);

                    grid[y, x] = new AsciiCell(glyph, hexColor);
                    luminanceGrid[y, x] = lum;
                }
            }
        });

        if (edgeAware && clampedWidth >= 3 && targetHeight >= 3)
        {
            ApplySobelDirectionalEdges(grid, luminanceGrid, colorMode, lightBackground);
        }

        var (plainText, coloredHtml) = BuildAsciiTextAndHtml(grid, colorMode, lightBackground);

        return new AsciiResult(
            Columns: clampedWidth,
            Rows: targetHeight,
            PlainText: plainText,
            ColoredHtml: coloredHtml,
            Grid: grid,
            LightBackground: lightBackground);
    }

    // -------------------------------------------------------------------------
    // 2. Image-to-Pixel Art Pipeline
    // -------------------------------------------------------------------------

    /// <summary>
    /// Downsamples raw image bytes to a target pixel grid, quantizes colors to a hex palette
    /// (with optional Floyd-Steinberg dithering), and produces a crisp NearestNeighbor-upscaled Base64 PNG.
    /// </summary>
    public Task<PixelArtResult> ConvertToPixelArtAsync(
        byte[] imageBytes,
        int gridSize = 32,
        IReadOnlyList<string>? hexPalette = null,
        bool applyDithering = false,
        PixelResampleMode resampleMode = PixelResampleMode.Box,
        float brightness = 1.0f,
        float contrast = 1.0f,
        bool invertBrightness = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(imageBytes);
        if (imageBytes.Length == 0)
        {
            throw new ArgumentException("Image byte buffer cannot be empty.", nameof(imageBytes));
        }

        using var stream = new MemoryStream(imageBytes, writable: false);
        return ConvertToPixelArtAsync(
            stream,
            gridSize,
            hexPalette,
            applyDithering,
            resampleMode,
            brightness,
            contrast,
            invertBrightness,
            ct);
    }

    /// <summary>
    /// Downsamples an image stream to a target pixel grid, quantizes colors to a hex palette
    /// (with optional Floyd-Steinberg dithering), and produces a crisp NearestNeighbor-upscaled Base64 PNG.
    /// </summary>
    public async Task<PixelArtResult> ConvertToPixelArtAsync(
        Stream imageStream,
        int gridSize = 32,
        IReadOnlyList<string>? hexPalette = null,
        bool applyDithering = false,
        PixelResampleMode resampleMode = PixelResampleMode.Box,
        float brightness = 1.0f,
        float contrast = 1.0f,
        bool invertBrightness = false,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(imageStream);

        var useOriginalColors = hexPalette is null || hexPalette.Count == 0;
        var palette = useOriginalColors ? [] : ParsePalette(hexPalette!);
        var clampedGrid = Math.Clamp(gridSize, 4, 256);
        var clampedBrightness = Math.Clamp(brightness, 0.1f, 3.0f);
        var clampedContrast = Math.Clamp(contrast, 0.1f, 3.0f);

        using var source = await Image.LoadAsync<Rgba32>(imageStream, ct);

        // Preserve source aspect ratio while fitting inside gridSize x gridSize.
        var (targetWidth, targetHeight) = CalculateContainedDimensions(source.Width, source.Height, clampedGrid);

        IResampler sampler = resampleMode == PixelResampleMode.NearestNeighbor
            ? KnownResamplers.NearestNeighbor
            : KnownResamplers.Box;

        source.Mutate(ctx =>
        {
            ctx.Resize(new ResizeOptions
            {
                Size = new Size(targetWidth, targetHeight),
                Mode = ResizeMode.Stretch,
                Sampler = sampler
            });

            if (Math.Abs(clampedBrightness - 1.0f) > 0.001f)
            {
                ctx.Brightness(clampedBrightness);
            }

            if (Math.Abs(clampedContrast - 1.0f) > 0.001f)
            {
                ctx.Contrast(clampedContrast);
            }

            if (invertBrightness)
            {
                ctx.Invert();
            }
        });

        var hexGrid = new string[targetHeight, targetWidth];
        using var quantized = new Image<Rgba32>(targetWidth, targetHeight);

        if (useOriginalColors)
        {
            source.ProcessPixelRows(quantized, (srcAccessor, dstAccessor) =>
            {
                for (var y = 0; y < srcAccessor.Height; y++)
                {
                    var srcRow = srcAccessor.GetRowSpan(y);
                    var dstRow = dstAccessor.GetRowSpan(y);
                    for (var x = 0; x < srcAccessor.Width; x++)
                    {
                        var pixel = srcRow[x];
                        dstRow[x] = pixel;
                        hexGrid[y, x] = $"#{pixel.R:X2}{pixel.G:X2}{pixel.B:X2}";
                    }
                }
            });
        }
        else if (applyDithering)
        {
            QuantizeWithFloydSteinberg(source, quantized, palette, hexGrid);
        }
        else
        {
            QuantizeDirect(source, quantized, palette, hexGrid);
        }

        // Upscale cleanly using NearestNeighbor so every pixel stays razor-sharp without blur.
        var scaleFactor = Math.Max(1, DefaultMinPreviewDimension / Math.Max(targetWidth, targetHeight));
        var upscaledWidth = targetWidth * scaleFactor;
        var upscaledHeight = targetHeight * scaleFactor;

        using var upscaled = quantized.Clone(ctx => ctx.Resize(new ResizeOptions
        {
            Size = new Size(upscaledWidth, upscaledHeight),
            Mode = ResizeMode.Stretch,
            Sampler = KnownResamplers.NearestNeighbor
        }));

        await using var pngStream = new MemoryStream();
        await upscaled.SaveAsPngAsync(pngStream, ct);
        var base64Png = Convert.ToBase64String(pngStream.ToArray());

        return new PixelArtResult(
            Width: targetWidth,
            Height: targetHeight,
            UpscaledWidth: upscaledWidth,
            UpscaledHeight: upscaledHeight,
            Base64Png: base64Png,
            HexGrid: hexGrid);
    }

    /// <summary>
    /// Rebuilds PlainText and run-length-batched ColoredHtml from an edited <see cref="AsciiCell"/> grid.
    /// </summary>
    public static (string PlainText, string ColoredHtml) BuildAsciiTextAndHtml(
        AsciiCell[,] grid,
        AsciiColorMode colorMode)
        => BuildAsciiTextAndHtml(grid, colorMode, lightBackground: false);

    /// <summary>
    /// Rebuilds PlainText and run-length-batched ColoredHtml from an edited <see cref="AsciiCell"/> grid.
    /// </summary>
    public static (string PlainText, string ColoredHtml) BuildAsciiTextAndHtml(
        AsciiCell[,] grid,
        AsciiColorMode colorMode,
        bool lightBackground)
    {
        ArgumentNullException.ThrowIfNull(grid);
        var rows = grid.GetLength(0);
        var cols = grid.GetLength(1);

        var plainBuilder = new StringBuilder(rows * (cols + 1));
        var htmlBuilder = new StringBuilder(rows * cols * 12);
        var monoColor = lightBackground ? "#181818" : "#EAE6DF";

        for (var y = 0; y < rows; y++)
        {
            string? activeRunColor = null;
            var runText = new StringBuilder(cols);

            for (var x = 0; x < cols; x++)
            {
                var cell = grid[y, x];
                plainBuilder.Append(cell.Glyph);

                if (colorMode == AsciiColorMode.Monochrome)
                {
                    runText.Append(cell.Glyph);
                    continue;
                }

                if (activeRunColor is null)
                {
                    activeRunColor = cell.HexColor;
                    runText.Append(cell.Glyph);
                }
                else if (string.Equals(activeRunColor, cell.HexColor, StringComparison.Ordinal))
                {
                    runText.Append(cell.Glyph);
                }
                else
                {
                    AppendColoredSpan(htmlBuilder, activeRunColor, runText);
                    runText.Clear();
                    activeRunColor = cell.HexColor;
                    runText.Append(cell.Glyph);
                }
            }

            if (colorMode == AsciiColorMode.Monochrome)
            {
                if (lightBackground)
                {
                    AppendColoredSpan(htmlBuilder, monoColor, runText);
                }
                else
                {
                    htmlBuilder.Append(WebUtility.HtmlEncode(runText.ToString()));
                }
            }
            else if (runText.Length > 0 && activeRunColor is not null)
            {
                AppendColoredSpan(htmlBuilder, activeRunColor, runText);
            }

            if (y < rows - 1)
            {
                plainBuilder.Append('\n');
                htmlBuilder.Append('\n');
            }
        }

        return (plainBuilder.ToString(), htmlBuilder.ToString());
    }

    /// <summary>
    /// Creates a lightweight <see cref="PixelArtResult"/> from a 2D hex color grid without encoding a preview PNG.
    /// </summary>
    public static PixelArtResult CreatePixelArtFromHexGrid(string[,] hexGrid)
    {
        ArgumentNullException.ThrowIfNull(hexGrid);
        var height = hexGrid.GetLength(0);
        var width = hexGrid.GetLength(1);
        var scaleFactor = Math.Max(1, DefaultMinPreviewDimension / Math.Max(1, Math.Max(width, height)));

        return new PixelArtResult(
            Width: width,
            Height: height,
            UpscaledWidth: width * scaleFactor,
            UpscaledHeight: height * scaleFactor,
            Base64Png: string.Empty,
            HexGrid: hexGrid);
    }

    /// <summary>
    /// Renders a 2D hex color grid into native 1x1 PNG bytes for thumbnails or source recovery.
    /// </summary>
    public static byte[] RenderHexGridToPngBytes(string[,] hexGrid)
    {
        ArgumentNullException.ThrowIfNull(hexGrid);
        var height = hexGrid.GetLength(0);
        var width = hexGrid.GetLength(1);

        using var buffer = new Image<Rgba32>(Math.Max(1, width), Math.Max(1, height));
        buffer.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < width; x++)
                {
                    var hex = hexGrid[y, x];
                    row[x] = string.IsNullOrWhiteSpace(hex)
                        ? new Rgba32(0, 0, 0, 0)
                        : ParseHexColor(hex);
                }
            }
        });

        using var pngStream = new MemoryStream();
        buffer.SaveAsPng(pngStream);
        return pngStream.ToArray();
    }

    /// <summary>
    /// Renders a 2D hex color grid into a compact native 1x1 Base64 PNG string.
    /// </summary>
    public static string RenderHexGridToBase64Png(string[,] hexGrid)
        => Convert.ToBase64String(RenderHexGridToPngBytes(hexGrid));

    /// <summary>
    /// Decodes a legacy Base64 PNG image back into a 2D hex color grid.
    /// </summary>
    public static string[,]? DecodePngBase64ToHexGrid(string? base64Png)
    {
        if (string.IsNullOrWhiteSpace(base64Png))
        {
            return null;
        }

        try
        {
            var bytes = Convert.FromBase64String(base64Png);
            using var img = Image.Load<Rgba32>(bytes);
            var grid = new string[img.Height, img.Width];
            img.ProcessPixelRows(accessor =>
            {
                for (var y = 0; y < accessor.Height; y++)
                {
                    var row = accessor.GetRowSpan(y);
                    for (var x = 0; x < accessor.Width; x++)
                    {
                        var p = row[x];
                        grid[y, x] = p.A < 128 ? string.Empty : FormatHexColor(p);
                    }
                }
            });
            return grid;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Re-renders an edited 2D hex color grid into a crisp NearestNeighbor-upscaled Base64 PNG.
    /// Useful after interactive pixel-paint edits on the canvas.
    /// </summary>
    public static PixelArtResult RenderHexGridToPixelArt(string[,] hexGrid)
    {
        ArgumentNullException.ThrowIfNull(hexGrid);
        var height = hexGrid.GetLength(0);
        var width = hexGrid.GetLength(1);

        using var buffer = new Image<Rgba32>(width, height);
        buffer.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < width; x++)
                {
                    var hex = hexGrid[y, x];
                    row[x] = string.IsNullOrWhiteSpace(hex)
                        ? new Rgba32(0, 0, 0, 0)
                        : ParseHexColor(hex);
                }
            }
        });

        var scaleFactor = Math.Max(1, DefaultMinPreviewDimension / Math.Max(width, height));
        var upscaledWidth = width * scaleFactor;
        var upscaledHeight = height * scaleFactor;

        using var upscaled = buffer.Clone(ctx => ctx.Resize(new ResizeOptions
        {
            Size = new Size(upscaledWidth, upscaledHeight),
            Mode = ResizeMode.Stretch,
            Sampler = KnownResamplers.NearestNeighbor
        }));

        using var pngStream = new MemoryStream();
        upscaled.SaveAsPng(pngStream);

        return new PixelArtResult(
            Width: width,
            Height: height,
            UpscaledWidth: upscaledWidth,
            UpscaledHeight: upscaledHeight,
            Base64Png: Convert.ToBase64String(pngStream.ToArray()),
            HexGrid: hexGrid);
    }

    /// <summary>
    /// Generates a synthetic retro sample PNG in memory so users can test the studio immediately.
    /// </summary>
    public static string SampleArtworkName(int sampleIndex) => sampleIndex switch
    {
        1 => "mountain-sunset",
        2 => "flower",
        3 => "cat",
        4 => "ocean",
        5 => "apple",
        _ => "synthwave"
    };

    public static byte[] CreateBlankArtworkPng(int size = 128)
    {
        using var img = new Image<Rgba32>(size, size, new Rgba32(0, 0, 0, 0));
        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    public static byte[] CreateSampleArtworkPng(int size = 128, int variant = 0)
    {
        using var img = new Image<Rgba32>(size, size);
        var cx = size / 2.0;
        var cy = size / 2.0;
        var radius = size * 0.36;

        img.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < size; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < size; x++)
                {
                    if (variant is > 0 and <= 5)
                    {
                        row[x] = GetSampleArtworkColor(x, y, size, variant);
                        continue;
                    }

                    var dx = x - cx;
                    var dy = y - cy;
                    var dist = Math.Sqrt((dx * dx) + (dy * dy));

                    if (dist <= radius)
                    {
                        // Shaded synthwave orb
                        var light = Math.Clamp(1.0 - (Math.Sqrt(Math.Pow(x - cx * 0.72, 2) + Math.Pow(y - cy * 0.68, 2)) / (radius * 1.45)), 0.0, 1.0);
                        var r = (byte)(40 + light * 215);
                        var g = (byte)(20 + light * 165);
                        var b = (byte)(120 + (1.0 - light) * 135);
                        row[x] = new Rgba32(r, g, b, 255);
                    }
                    else
                    {
                        // Deep gradient sky + retro horizon grid
                        var skyT = (double)y / size;
                        var isHorizonLine = y > size * 0.66 && (y % 8 == 0 || (x - (size / 2)) % 12 == 0);
                        if (isHorizonLine)
                        {
                            row[x] = new Rgba32(34, 211, 238, 255);
                        }
                        else
                        {
                            row[x] = new Rgba32(
                                (byte)(12 + skyT * 36),
                                (byte)(14 + skyT * 18),
                                (byte)(28 + skyT * 48),
                                255);
                        }
                    }
                }
            }
        });

        using var ms = new MemoryStream();
        img.SaveAsPng(ms);
        return ms.ToArray();
    }

    private static Rgba32 GetSampleArtworkColor(int x, int y, int size, int variant)
    {
        var u = x / (double)size;
        var v = y / (double)size;
        var cx = size * 0.5;
        var cy = size * 0.5;
        var dx = x - cx;
        var dy = y - cy;

        return variant switch
        {
            1 => v > 0.62 + 0.12 * Math.Sin(u * 12)
                ? new Rgba32(21, 54, 72)
                : Math.Pow(dx / (size * 0.12), 2) + Math.Pow((y - size * 0.28) / (size * 0.12), 2) < 1
                    ? new Rgba32(255, 190, 92)
                    : new Rgba32((byte)(30 + v * 50), (byte)(48 + v * 36), (byte)(85 + v * 48)),
            2 => IsFlowerPetal(x, y, size)
                ? new Rgba32(235, 93, 120)
                : Math.Pow(dx / (size * 0.14), 2) + Math.Pow((dy + size * 0.18) / (size * 0.14), 2) < 1
                    ? new Rgba32(255, 202, 83)
                    : Math.Abs(x - cx) < size * 0.035 && y > size * 0.53
                        ? new Rgba32(77, 151, 94)
                        : new Rgba32(27, 38, 43),
            3 => IsCatEar(x, y, size) || Math.Pow(dx / (size * 0.34), 2) + Math.Pow((dy + size * 0.02) / (size * 0.34), 2) < 1
                ? new Rgba32(217, 128, 79)
                : IsCatEye(x, y, size)
                    ? new Rgba32(255, 214, 110)
                    : new Rgba32(34, 43, 65),
            4 => v < 0.55
                ? Math.Pow((x - size * 0.72) / (size * 0.11), 2) + Math.Pow((y - size * 0.26) / (size * 0.11), 2) < 1
                    ? new Rgba32(255, 205, 115)
                    : new Rgba32(55, 121, 164)
                : (int)(y / Math.Max(1, size * 0.08)) % 2 == (int)(x / Math.Max(1, size * 0.16)) % 2
                    ? new Rgba32(33, 99, 133)
                    : new Rgba32(24, 67, 103),
            5 => Math.Pow(dx / (size * 0.31), 2) + Math.Pow((dy + size * 0.02) / (size * 0.34), 2) < 1
                ? new Rgba32(202, 54, 61)
                : Math.Abs(x - cx) < size * 0.035 && y < size * 0.22
                    ? new Rgba32(113, 79, 45)
                    : (x > cx && x < size * 0.72 && y < size * 0.26)
                        ? new Rgba32(92, 174, 85)
                        : new Rgba32(31, 57, 48),
            _ => new Rgba32(34, 211, 238)
        };
    }

    private static bool IsFlowerPetal(int x, int y, int size)
    {
        var cx = size * 0.5;
        var cy = size * 0.38;
        for (var petal = 0; petal < 6; petal++)
        {
            var angle = petal * Math.PI / 3;
            var px = cx + Math.Cos(angle) * size * 0.15;
            var py = cy + Math.Sin(angle) * size * 0.15;
            if (Math.Pow((x - px) / (size * 0.11), 2) + Math.Pow((y - py) / (size * 0.11), 2) < 1)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsCatEar(int x, int y, int size)
    {
        var u = x / (double)size;
        var v = y / (double)size;
        return v < 0.38 && (u is > 0.19 and < 0.39 || u is > 0.61 and < 0.81);
    }

    private static bool IsCatEye(int x, int y, int size)
    {
        var yEye = size * 0.48;
        return Math.Pow((x - size * 0.39) / (size * 0.035), 2) + Math.Pow((y - yEye) / (size * 0.055), 2) < 1
            || Math.Pow((x - size * 0.61) / (size * 0.035), 2) + Math.Pow((y - yEye) / (size * 0.055), 2) < 1;
    }

    // -------------------------------------------------------------------------
    // Unit-Testable Pure Helper Methods
    // -------------------------------------------------------------------------

    /// <summary>
    /// Computes perceptual ITU-R BT.601 luminance: 0.299R + 0.587G + 0.114B.
    /// </summary>
    public static double ComputeLuminance(byte r, byte g, byte b)
        => (0.299 * r) + (0.587 * g) + (0.114 * b);

    /// <summary>
    /// Adjusts output ASCII rows to compensate for terminal characters being ~2x taller than wide.
    /// </summary>
    public static int CalculateAspectAdjustedHeight(
        int sourceWidth,
        int sourceHeight,
        int targetWidth,
        double fontAspectRatio = DefaultFontAspectRatio)
    {
        if (sourceWidth <= 0) throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        if (sourceHeight <= 0) throw new ArgumentOutOfRangeException(nameof(sourceHeight));
        if (targetWidth <= 0) throw new ArgumentOutOfRangeException(nameof(targetWidth));
        if (fontAspectRatio <= 0) throw new ArgumentOutOfRangeException(nameof(fontAspectRatio));

        var aspect = (double)sourceHeight / sourceWidth;
        return Math.Max(1, (int)Math.Round(targetWidth * aspect * fontAspectRatio));
    }

    /// <summary>
    /// Fits source dimensions inside a square maxGridSize bounding box while preserving aspect ratio.
    /// </summary>
    public static (int Width, int Height) CalculateContainedDimensions(int sourceWidth, int sourceHeight, int maxGridSize)
    {
        if (sourceWidth <= 0) throw new ArgumentOutOfRangeException(nameof(sourceWidth));
        if (sourceHeight <= 0) throw new ArgumentOutOfRangeException(nameof(sourceHeight));
        if (maxGridSize <= 0) throw new ArgumentOutOfRangeException(nameof(maxGridSize));

        if (sourceWidth >= sourceHeight)
        {
            var height = Math.Max(1, (int)Math.Round(maxGridSize * ((double)sourceHeight / sourceWidth)));
            return (maxGridSize, height);
        }

        var width = Math.Max(1, (int)Math.Round(maxGridSize * ((double)sourceWidth / sourceHeight)));
        return (width, maxGridSize);
    }

    /// <summary>
    /// Maps luminance [0..255] to a glyph in <paramref name="characterRamp"/>.
    /// Assumes ramp is ordered from densest ink (index 0) to empty/lightest (last index).
    /// </summary>
    public static char MapLuminanceToChar(double luminance, string characterRamp, bool invertBrightness)
    {
        if (string.IsNullOrEmpty(characterRamp))
        {
            throw new ArgumentException("Character ramp cannot be null or empty.", nameof(characterRamp));
        }

        var normalized = Math.Clamp(luminance / 255.0, 0.0, 1.0);
        var position = invertBrightness ? normalized : 1.0 - normalized;
        var index = (int)Math.Round(position * (characterRamp.Length - 1));
        return characterRamp[Math.Clamp(index, 0, characterRamp.Length - 1)];
    }

    /// <summary>
    /// Maps luminance [0..255] to a classic CRT Matrix phosphor green shade.
    /// </summary>
    public static Rgba32 ComputeMatrixGreenColor(double luminance, bool lightBackground = false)
    {
        var t = Math.Clamp(luminance / 255.0, 0.0, 1.0);
        if (lightBackground)
        {
            var g = (byte)Math.Clamp((int)Math.Round(75 + (t * 85)), 0, 255);
            var r = (byte)Math.Clamp((int)Math.Round(t * 25), 0, 255);
            var b = (byte)Math.Clamp((int)Math.Round(t * 30), 0, 255);
            return new Rgba32(r, g, b, 255);
        }

        var green = (byte)Math.Clamp((int)Math.Round(40 + (t * 215)), 0, 255);
        var red = (byte)Math.Clamp((int)Math.Round(t * 70), 0, 255);
        var blue = (byte)Math.Clamp((int)Math.Round(t * 50), 0, 255);
        return new Rgba32(red, green, blue, 255);
    }

    /// <summary>
    /// Parses a CSS hex color string (#RGB, #RRGGBB, or #RRGGBBAA) into an <see cref="Rgba32"/>.
    /// </summary>
    public static Rgba32 ParseHexColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            throw new ArgumentException("Hex color cannot be null or empty.", nameof(hex));
        }

        var span = hex.AsSpan().Trim();
        if (span.StartsWith("#"))
        {
            span = span[1..];
        }

        if (span.Length == 3)
        {
            var r = ParseHexNibble(span[0]);
            var g = ParseHexNibble(span[1]);
            var b = ParseHexNibble(span[2]);
            return new Rgba32((byte)(r * 17), (byte)(g * 17), (byte)(b * 17), 255);
        }

        if (span.Length is 6 or 8)
        {
            var r = byte.Parse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var g = byte.Parse(span.Slice(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var b = byte.Parse(span.Slice(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            var a = span.Length == 8
                ? byte.Parse(span.Slice(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)
                : (byte)255;
            return new Rgba32(r, g, b, a);
        }

        throw new FormatException($"Invalid hex color format: '{hex}'.");
    }

    /// <summary>
    /// Formats an <see cref="Rgba32"/> color as uppercase #RRGGBB.
    /// </summary>
    public static string FormatHexColor(Rgba32 color)
        => $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    /// <summary>
    /// Finds the nearest palette color using squared Euclidean RGB distance.
    /// </summary>
    public static Rgba32 FindNearestPaletteColor(byte r, byte g, byte b, ReadOnlySpan<Rgba32> palette)
    {
        if (palette.IsEmpty)
        {
            throw new ArgumentException("Palette cannot be empty.", nameof(palette));
        }

        var bestColor = palette[0];
        var bestDistSq = long.MaxValue;

        for (var i = 0; i < palette.Length; i++)
        {
            var candidate = palette[i];
            long dr = r - candidate.R;
            long dg = g - candidate.G;
            long db = b - candidate.B;
            var distSq = (dr * dr) + (dg * dg) + (db * db);

            if (distSq < bestDistSq)
            {
                bestDistSq = distSq;
                bestColor = candidate;
                if (distSq == 0)
                {
                    break;
                }
            }
        }

        return bestColor;
    }

    // -------------------------------------------------------------------------
    // Private Conversion Helpers
    // -------------------------------------------------------------------------

    private static (char Glyph, string HexColor, double Luminance) ConvertPixelToAsciiCell(
        Rgba32 pixel,
        string characterRamp,
        bool effectiveInvert,
        AsciiColorMode colorMode,
        bool lightBackground,
        string? customColor = null)
    {
        // Composite semi-transparent pixels over the active studio canvas tone.
        var alphaFactor = pixel.A / 255.0;
        var bgR = lightBackground ? 245.0 : 0.0;
        var bgG = lightBackground ? 242.0 : 0.0;
        var bgB = lightBackground ? 235.0 : 0.0;
        var r = (byte)Math.Round((pixel.R * alphaFactor) + (bgR * (1.0 - alphaFactor)));
        var g = (byte)Math.Round((pixel.G * alphaFactor) + (bgG * (1.0 - alphaFactor)));
        var b = (byte)Math.Round((pixel.B * alphaFactor) + (bgB * (1.0 - alphaFactor)));

        var luminance = ComputeLuminance(r, g, b);
        var glyph = pixel.A < 16 && !effectiveInvert
            ? ' '
            : MapLuminanceToChar(luminance, characterRamp, effectiveInvert);

        var hexColor = colorMode switch
        {
            AsciiColorMode.Monochrome => lightBackground ? "#181818" : "#EAE6DF",
            AsciiColorMode.MatrixGreen => FormatHexColor(ComputeMatrixGreenColor(luminance, lightBackground)),
            AsciiColorMode.FullColorHtml => FormatHexColor(new Rgba32(r, g, b, 255)),
            AsciiColorMode.White => "#FFFFFF",
            AsciiColorMode.Black => "#000000",
            AsciiColorMode.Custom => string.IsNullOrWhiteSpace(customColor) ? "#E5A030" : customColor,
            _ => lightBackground ? "#181818" : "#EAE6DF"
        };

        return (glyph, hexColor, luminance);
    }

    private static void ApplySobelDirectionalEdges(
        AsciiCell[,] grid,
        double[,] luminanceGrid,
        AsciiColorMode colorMode,
        bool lightBackground)
    {
        const double EdgeThreshold = 150.0;

        var rows = luminanceGrid.GetLength(0);
        var cols = luminanceGrid.GetLength(1);

        for (var y = 0; y < rows; y++)
        {
            var y0 = Math.Max(0, y - 1);
            var y2 = Math.Min(rows - 1, y + 1);

            for (var x = 0; x < cols; x++)
            {
                var x0 = Math.Max(0, x - 1);
                var x2 = Math.Min(cols - 1, x + 1);

                var tl = luminanceGrid[y0, x0];
                var tc = luminanceGrid[y0, x];
                var tr = luminanceGrid[y0, x2];
                var ml = luminanceGrid[y, x0];
                var mr = luminanceGrid[y, x2];
                var bl = luminanceGrid[y2, x0];
                var bc = luminanceGrid[y2, x];
                var br = luminanceGrid[y2, x2];

                var gx = (-tl + tr) + (-2.0 * ml + 2.0 * mr) + (-bl + br);
                var gy = (-tl - 2.0 * tc - tr) + (bl + 2.0 * bc + br);
                var mag = Math.Sqrt((gx * gx) + (gy * gy));
                if (mag < EdgeThreshold)
                {
                    continue;
                }

                // Gradient (gx, gy) is perpendicular to the edge in y-down screen coordinates.
                var angleDeg = Math.Atan2(gy, gx) * (180.0 / Math.PI);
                if (angleDeg < 0)
                {
                    angleDeg += 180.0;
                }

                var edgeGlyph = angleDeg switch
                {
                    < 22.5 or >= 157.5 => '|',
                    < 67.5 => '/',
                    < 112.5 => '-',
                    _ => '\\'
                };

                var current = grid[y, x];
                var edgeColor = current.HexColor;
                if (colorMode == AsciiColorMode.FullColorHtml)
                {
                    var lum = luminanceGrid[y, x];
                    if (!lightBackground && lum < 55)
                    {
                        edgeColor = "#B8B3AA";
                    }
                    else if (lightBackground && lum > 205)
                    {
                        edgeColor = "#3A3733";
                    }
                }

                grid[y, x] = new AsciiCell(edgeGlyph, edgeColor);
            }
        }
    }

    private static void AppendColoredSpan(StringBuilder htmlBuilder, string hexColor, StringBuilder runText)
    {
        htmlBuilder.Append("<span style=\"color:")
            .Append(hexColor)
            .Append("\">")
            .Append(WebUtility.HtmlEncode(runText.ToString()))
            .Append("</span>");
    }

    private static Rgba32[] ParsePalette(IReadOnlyList<string> hexPalette)
    {
        var parsed = new Rgba32[hexPalette.Count];
        for (var i = 0; i < hexPalette.Count; i++)
        {
            parsed[i] = ParseHexColor(hexPalette[i]);
        }
        return parsed;
    }

    private static void QuantizeDirect(
        Image<Rgba32> source,
        Image<Rgba32> destination,
        Rgba32[] palette,
        string[,] hexGrid)
    {
        source.ProcessPixelRows(destination, (srcAccessor, dstAccessor) =>
        {
            ReadOnlySpan<Rgba32> paletteSpan = palette;

            for (var y = 0; y < srcAccessor.Height; y++)
            {
                var srcRow = srcAccessor.GetRowSpan(y);
                var dstRow = dstAccessor.GetRowSpan(y);

                for (var x = 0; x < srcAccessor.Width; x++)
                {
                    var pixel = srcRow[x];
                    if (pixel.A < 128)
                    {
                        dstRow[x] = new Rgba32(0, 0, 0, 0);
                        hexGrid[y, x] = string.Empty;
                        continue;
                    }

                    var nearest = FindNearestPaletteColor(pixel.R, pixel.G, pixel.B, paletteSpan);
                    dstRow[x] = new Rgba32(nearest.R, nearest.G, nearest.B, 255);
                    hexGrid[y, x] = FormatHexColor(nearest);
                }
            }
        });
    }

    private static void QuantizeWithFloydSteinberg(
        Image<Rgba32> source,
        Image<Rgba32> destination,
        Rgba32[] palette,
        string[,] hexGrid)
    {
        var width = source.Width;
        var height = source.Height;

        var rBuf = new float[height, width];
        var gBuf = new float[height, width];
        var bBuf = new float[height, width];
        var opaque = new bool[height, width];

        source.ProcessPixelRows(accessor =>
        {
            for (var y = 0; y < height; y++)
            {
                var row = accessor.GetRowSpan(y);
                for (var x = 0; x < width; x++)
                {
                    var p = row[x];
                    opaque[y, x] = p.A >= 128;
                    rBuf[y, x] = p.R;
                    gBuf[y, x] = p.G;
                    bBuf[y, x] = p.B;
                }
            }
        });

        destination.ProcessPixelRows(dstAccessor =>
        {
            ReadOnlySpan<Rgba32> paletteSpan = palette;

            for (var y = 0; y < height; y++)
            {
                var dstRow = dstAccessor.GetRowSpan(y);

                for (var x = 0; x < width; x++)
                {
                    if (!opaque[y, x])
                    {
                        dstRow[x] = new Rgba32(0, 0, 0, 0);
                        hexGrid[y, x] = string.Empty;
                        continue;
                    }

                    var oldR = (byte)Math.Clamp((int)Math.Round(rBuf[y, x]), 0, 255);
                    var oldG = (byte)Math.Clamp((int)Math.Round(gBuf[y, x]), 0, 255);
                    var oldB = (byte)Math.Clamp((int)Math.Round(bBuf[y, x]), 0, 255);

                    var nearest = FindNearestPaletteColor(oldR, oldG, oldB, paletteSpan);
                    dstRow[x] = new Rgba32(nearest.R, nearest.G, nearest.B, 255);
                    hexGrid[y, x] = FormatHexColor(nearest);

                    var errR = rBuf[y, x] - nearest.R;
                    var errG = gBuf[y, x] - nearest.G;
                    var errB = bBuf[y, x] - nearest.B;

                    // Classic Floyd-Steinberg diffusion kernel:
                    //       *   7/16
                    // 3/16 5/16 1/16
                    DiffuseError(rBuf, gBuf, bBuf, opaque, width, height, x + 1, y, errR, errG, errB, 7f / 16f);
                    DiffuseError(rBuf, gBuf, bBuf, opaque, width, height, x - 1, y + 1, errR, errG, errB, 3f / 16f);
                    DiffuseError(rBuf, gBuf, bBuf, opaque, width, height, x, y + 1, errR, errG, errB, 5f / 16f);
                    DiffuseError(rBuf, gBuf, bBuf, opaque, width, height, x + 1, y + 1, errR, errG, errB, 1f / 16f);
                }
            }
        });
    }

    private static void DiffuseError(
        float[,] rBuf,
        float[,] gBuf,
        float[,] bBuf,
        bool[,] opaque,
        int width,
        int height,
        int nx,
        int ny,
        float errR,
        float errG,
        float errB,
        float weight)
    {
        if (nx < 0 || nx >= width || ny < 0 || ny >= height || !opaque[ny, nx])
        {
            return;
        }

        rBuf[ny, nx] += errR * weight;
        gBuf[ny, nx] += errG * weight;
        bBuf[ny, nx] += errB * weight;
    }

    private static int ParseHexNibble(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => 10 + (c - 'a'),
        >= 'A' and <= 'F' => 10 + (c - 'A'),
        _ => throw new FormatException($"Invalid hex digit '{c}'.")
    };
}
