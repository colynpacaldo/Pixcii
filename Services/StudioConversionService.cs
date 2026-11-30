using System.Text.Json;
using System.Text.RegularExpressions;
using Pixcii.Data;
using Pixcii.Data.Models;
using SixLabors.ImageSharp;

namespace Pixcii.Services;

/// <summary>
/// Manages source image buffers (file, paste, drop, URL), ASCII/pixel conversion settings,
/// quick presets, edge-aware Sobel conversion, and debounced conversion runs.
/// </summary>
public sealed partial class StudioConversionService(
    MediaConversionService conversionService,
    ProjectService projectService,
    StudioStateService studioState,
    IHttpClientFactory httpClientFactory) : IDisposable
{
    private const int MaxSourceBytes = 5 * 1024 * 1024;

    [GeneratedRegex(@"#?[0-9a-fA-F]{6}\b|#?[0-9a-fA-F]{3}\b")]
    private static partial Regex HexTokenRegex();

    private sealed record LospecPaletteResponse(string? Name, string[]? Colors);

    public event Action? OnChange;

    private CancellationTokenSource? _conversionCts;

    public byte[]? SourceBytes { get; private set; }
    public string? SourcePreviewDataUrl { get; private set; }
    public string SourceFileName { get; private set; } = "No image loaded";

    public int AsciiWidth { get; private set; } = 64;
    public double FontAspectRatio { get; private set; } = 0.50;
    public int PixelGridSize { get; private set; } = 32;
    public float Brightness { get; private set; } = 1.0f;
    public float Contrast { get; private set; } = 1.0f;
    public bool InvertBrightness { get; private set; }
    public bool LightBackground { get; private set; }
    public bool EdgeAware { get; private set; }
    public AsciiQuickPreset? ActivePreset { get; private set; }

    public string RampPreset { get; private set; } = "Standard";
    public string CustomRamp { get; private set; } = AsciiRamps.Standard;
    public AsciiColorMode AsciiColorMode { get; private set; } = AsciiColorMode.FullColorHtml;
    public string CustomAsciiColor { get; private set; } = "#E5A030";

    public IReadOnlyList<CustomPalette> Palettes { get; private set; } = [];
    public Guid SelectedPaletteId { get; private set; }
    public bool ApplyDithering { get; private set; }

    public bool IsConverting { get; private set; }
    public bool IsFetchingUrl { get; private set; }
    public string? LastError { get; private set; }

    public bool HasModifiedConversionSettings =>
        Math.Abs(Brightness - 1.0f) > 0.01f ||
        Math.Abs(Contrast - 1.0f) > 0.01f ||
        Math.Abs(FontAspectRatio - 0.50) > 0.01 ||
        InvertBrightness ||
        EdgeAware;

    public string[] ActivePaletteColors =>
        SelectedPaletteId == Guid.Empty
            ? []
            : Palettes.FirstOrDefault(p => p.Id == SelectedPaletteId)?.HexColors
              ?? ["#0F380F", "#306230", "#8BAC0F", "#9BBC0F"];

    public string SelectedPaletteName =>
        SelectedPaletteId == Guid.Empty
            ? "Original colors"
            : Palettes.FirstOrDefault(p => p.Id == SelectedPaletteId)?.Name ?? "Original colors";

    public string CurrentRamp => RampPreset == "Custom"
        ? (string.IsNullOrEmpty(CustomRamp) ? AsciiRamps.Standard : CustomRamp)
        : ResolveRamp(RampPreset);

    public async Task InitializePalettesAsync()
    {
        if (Palettes.Count > 0)
        {
            return;
        }

        await ReloadPalettesAsync();
    }

    public async Task ReloadPalettesAsync(Guid? selectPaletteId = null)
    {
        Palettes = await projectService.GetPalettesAsync();
        if (Palettes.Count > 0)
        {
            if (selectPaletteId.HasValue && (selectPaletteId.Value == Guid.Empty || Palettes.Any(p => p.Id == selectPaletteId.Value)))
            {
                SelectedPaletteId = selectPaletteId.Value;
            }
            else if (SelectedPaletteId != Guid.Empty && !Palettes.Any(p => p.Id == SelectedPaletteId))
            {
                SelectedPaletteId = Guid.Empty;
            }
        }

        NotifyChanged();
    }

    public async Task<(string Name, string[] HexColors)> FetchLospecPaletteAsync(
        string slugOrUrl,
        CancellationToken ct = default)
    {
        var input = slugOrUrl?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(input))
        {
            throw new ArgumentException("Enter a Lospec palette slug or URL (e.g. endesga-32).");
        }

        var slug = input;
        if (Uri.TryCreate(input, UriKind.Absolute, out var uri))
        {
            if (!uri.Host.EndsWith("lospec.com", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException("Enter a valid lospec.com palette URL or palette slug.");
            }
            slug = uri.AbsolutePath.Trim('/').Split('/').LastOrDefault() ?? string.Empty;
        }

        slug = slug.Replace(".json", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace(".hex", string.Empty, StringComparison.OrdinalIgnoreCase)
            .Trim('/');

        if (string.IsNullOrWhiteSpace(slug) || !slug.All(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'))
        {
            throw new ArgumentException("Invalid Lospec palette slug.");
        }

        using var client = httpClientFactory.CreateClient();
        client.Timeout = TimeSpan.FromSeconds(8);
        using var response = await client.GetAsync($"https://lospec.com/palette-list/{slug}.json", ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Lospec palette '{slug}' was not found ({(int)response.StatusCode}).");
        }

        var payload = await response.Content.ReadFromJsonAsync<LospecPaletteResponse>(cancellationToken: ct)
            ?? throw new InvalidOperationException("Failed to read Lospec palette response.");

        var colors = (payload.Colors ?? [])
            .Select(c => MediaConversionService.FormatHexColor(MediaConversionService.ParseHexColor(c)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(64)
            .ToArray();

        if (colors.Length < 2)
        {
            throw new InvalidOperationException("The Lospec palette returned fewer than 2 valid colors.");
        }

        var name = string.IsNullOrWhiteSpace(payload.Name) ? slug : payload.Name.Trim();
        return (name, colors);
    }

    public static string[] ParseHexPaletteText(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return [];
        }

        var matches = HexTokenRegex().Matches(rawText);
        var list = new List<string>(matches.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (Match match in matches)
        {
            try
            {
                var hex = MediaConversionService.FormatHexColor(MediaConversionService.ParseHexColor(match.Value));
                if (seen.Add(hex))
                {
                    list.Add(hex);
                    if (list.Count >= 64) break;
                }
            }
            catch
            {
                // Ignore invalid hex tokens.
            }
        }

        return [.. list];
    }

    public void ResetForNewProject()
    {
        CancelPendingConversion();
        SourceBytes = null;
        SourcePreviewDataUrl = null;
        SourceFileName = "No image loaded";
        AsciiWidth = 64;
        FontAspectRatio = 0.50;
        PixelGridSize = 32;
        Brightness = 1.0f;
        Contrast = 1.0f;
        InvertBrightness = false;
        LightBackground = false;
        EdgeAware = false;
        ActivePreset = null;
        RampPreset = "Standard";
        CustomRamp = AsciiRamps.Standard;
        AsciiColorMode = AsciiColorMode.FullColorHtml;
        LastError = null;
        NotifyChanged();
    }

    public void ApplyLoadedProjectSettings(
        int width,
        int height,
        string characterRamp,
        string paletteName,
        byte[]? sourceBytes,
        string sourceFileName,
        AsciiColorMode? asciiColorMode = null,
        bool lightBackground = false,
        double fontAspectRatio = 0.50,
        bool edgeAware = false)
    {
        CancelPendingConversion();
        SourceBytes = sourceBytes;
        SourcePreviewDataUrl = BuildPreviewDataUrl(sourceBytes);
        SourceFileName = sourceFileName;
        CustomRamp = string.IsNullOrWhiteSpace(characterRamp) ? AsciiRamps.Standard : characterRamp;
        RampPreset = MatchRampPreset(CustomRamp);
        AsciiWidth = Math.Clamp(width, 16, 160);
        PixelGridSize = Math.Clamp(Math.Max(width, height), 8, 128);
        FontAspectRatio = Math.Clamp(fontAspectRatio, 0.35, 1.0);
        LightBackground = lightBackground;
        EdgeAware = edgeAware;
        ActivePreset = null;
        if (asciiColorMode.HasValue)
        {
            AsciiColorMode = asciiColorMode.Value;
        }

        var matchedPalette = Palettes.FirstOrDefault(p =>
            string.Equals(p.Name, paletteName, StringComparison.OrdinalIgnoreCase));
        if (matchedPalette is not null)
        {
            SelectedPaletteId = matchedPalette.Id;
        }

        NotifyChanged();
    }

    public async Task LoadSampleImageAsync(int sampleIndex = 0)
    {
        SourceBytes = MediaConversionService.CreateSampleArtworkPng(128, sampleIndex);
        SourcePreviewDataUrl = BuildPreviewDataUrl(SourceBytes);
        SourceFileName = MediaConversionService.SampleArtworkName(sampleIndex) + ".png";
        await RunConversionAsync(CancellationToken.None);
        studioState.MarkDirty();
    }

    public Task StartBlankCanvasAsync()
        => LoadUploadedImageAsync(MediaConversionService.CreateBlankArtworkPng(128), "blank-canvas.png");

    public async Task LoadUploadedImageAsync(byte[] bytes, string fileName)
    {
        if (bytes.Length == 0)
        {
            throw new ArgumentException("Image data is empty.", nameof(bytes));
        }
        if (bytes.Length > MaxSourceBytes)
        {
            throw new ArgumentException("Image exceeds the 5 MB limit.", nameof(bytes));
        }
        if (IsGif(bytes, fileName))
        {
            throw new InvalidOperationException("GIFs aren't supported. Please use a PNG, JPG, or WebP image.");
        }
        if (!IsSupportedImage(bytes))
        {
            throw new InvalidOperationException("Please use a PNG, JPG, or WebP image.");
        }

        using (var probeStream = new MemoryStream(bytes, writable: false))
        {
            await Image.IdentifyAsync(probeStream);
        }

        SourceBytes = bytes;
        SourcePreviewDataUrl = BuildPreviewDataUrl(bytes);
        SourceFileName = string.IsNullOrWhiteSpace(fileName) ? "pasted-image.png" : fileName;
        await RunConversionAsync(CancellationToken.None);
        studioState.MarkDirty();
    }

    public async Task LoadFromUrlAsync(string rawUrl, CancellationToken ct = default)
    {
        if (!Uri.TryCreate(rawUrl?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Enter a valid http:// or https:// image URL.");
        }

        IsFetchingUrl = true;
        LastError = null;
        NotifyChanged();

        try
        {
            using var client = httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(10);

            using var response = await client.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();

            if (string.Equals(response.Content.Headers.ContentType?.MediaType, "image/gif", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("GIFs aren't supported. Please use a PNG, JPG, or WebP image.");
            }

            if (response.Content.Headers.ContentLength is > MaxSourceBytes)
            {
                throw new InvalidOperationException("Remote image exceeds the 5 MB limit.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            await using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int totalRead = 0;
            int bytesRead;
            while ((bytesRead = await stream.ReadAsync(buffer, ct)) > 0)
            {
                totalRead += bytesRead;
                if (totalRead > MaxSourceBytes)
                {
                    throw new InvalidOperationException("Remote image exceeds the 5 MB limit.");
                }
                ms.Write(buffer, 0, bytesRead);
            }

            var bytes = ms.ToArray();
            var fileName = Path.GetFileName(uri.AbsolutePath);
            if (string.IsNullOrWhiteSpace(fileName) || !fileName.Contains('.'))
            {
                fileName = "remote-image.png";
            }

            await LoadUploadedImageAsync(bytes, fileName);
        }
        finally
        {
            IsFetchingUrl = false;
            NotifyChanged();
        }
    }

    public async Task SwitchModeAsync(ProjectMode targetMode)
    {
        studioState.CaptureUndoSnapshot();
        studioState.SetMode(targetMode);
        studioState.MarkDirty();

        if (SourceBytes is { Length: > 0 })
        {
            await RunConversionAsync(CancellationToken.None);
        }
    }

    public async Task ApplyPresetAsync(AsciiQuickPreset preset)
    {
        if (studioState.CurrentProjectMode != ProjectMode.Ascii)
        {
            studioState.CaptureUndoSnapshot();
            studioState.SetMode(ProjectMode.Ascii);
        }

        ActivePreset = preset;
        InvertBrightness = false;

        switch (preset)
        {
            case AsciiQuickPreset.Terminal:
                LightBackground = false;
                RampPreset = "Standard";
                CustomRamp = AsciiRamps.Standard;
                AsciiColorMode = AsciiColorMode.FullColorHtml;
                EdgeAware = true;
                Brightness = 1.05f;
                Contrast = 1.15f;
                break;

            case AsciiQuickPreset.Newsprint:
                LightBackground = true;
                RampPreset = "Dense";
                CustomRamp = AsciiRamps.Dense;
                AsciiColorMode = AsciiColorMode.Monochrome;
                EdgeAware = false;
                Brightness = 1.00f;
                Contrast = 1.20f;
                break;

            case AsciiQuickPreset.Matrix:
                LightBackground = false;
                RampPreset = "Standard";
                CustomRamp = AsciiRamps.Standard;
                AsciiColorMode = AsciiColorMode.MatrixGreen;
                EdgeAware = true;
                Brightness = 1.05f;
                Contrast = 1.20f;
                break;

            case AsciiQuickPreset.Blocks:
                LightBackground = false;
                RampPreset = "Blocks";
                CustomRamp = AsciiRamps.Blocks;
                AsciiColorMode = AsciiColorMode.FullColorHtml;
                EdgeAware = false;
                Brightness = 1.00f;
                Contrast = 1.10f;
                break;
        }

        NotifyChanged();

        if (SourceBytes is { Length: > 0 })
        {
            await RunConversionAsync(CancellationToken.None);
        }
        else
        {
            await LoadSampleImageAsync();
        }
    }

    public void SetAsciiWidth(int value)
    {
        ActivePreset = null;
        AsciiWidth = value;
        ScheduleDebouncedConversion();
    }

    public void SetFontAspectRatio(double value)
    {
        ActivePreset = null;
        FontAspectRatio = Math.Clamp(value, 0.35, 1.00);
        ScheduleDebouncedConversion();
    }

    public void SetPixelGridSize(int value)
    {
        PixelGridSize = value;
        ScheduleDebouncedConversion();
    }

    public void SetBrightness(float value)
    {
        ActivePreset = null;
        Brightness = value;
        ScheduleDebouncedConversion();
    }

    public void SetContrast(float value)
    {
        ActivePreset = null;
        Contrast = value;
        ScheduleDebouncedConversion();
    }

    public void SetInvertBrightness(bool value)
    {
        ActivePreset = null;
        InvertBrightness = value;
        ScheduleDebouncedConversion();
    }

    public void SetLightBackground(bool value)
    {
        ActivePreset = null;
        LightBackground = value;

        if (SourceBytes is { Length: > 0 })
        {
            ScheduleDebouncedConversion();
        }
        else if (studioState.CurrentAscii is { } currentAscii)
        {
            var (plain, html) = MediaConversionService.BuildAsciiTextAndHtml(
                currentAscii.Grid, AsciiColorMode, LightBackground);
            var updated = currentAscii with
            {
                PlainText = plain,
                ColoredHtml = html,
                LightBackground = LightBackground
            };
            studioState.SetActiveCanvas(studioState.CurrentProjectMode, updated, studioState.CurrentPixel);
        }
        else
        {
            NotifyChanged();
        }
    }

    public void SetEdgeAware(bool value)
    {
        ActivePreset = null;
        EdgeAware = value;
        ScheduleDebouncedConversion();
    }

    public async Task ResetAdjustmentsAsync()
    {
        ActivePreset = null;
        Brightness = 1.0f;
        Contrast = 1.0f;
        FontAspectRatio = 0.50;
        InvertBrightness = false;
        EdgeAware = false;
        await RunConversionAsync(CancellationToken.None);
    }

    public void SetRampPreset(string preset)
    {
        ActivePreset = null;
        RampPreset = preset;
        if (preset != "Custom")
        {
            CustomRamp = ResolveRamp(preset);
        }
        ScheduleDebouncedConversion();
    }

    public void SetCustomRamp(string value)
    {
        ActivePreset = null;
        CustomRamp = string.IsNullOrEmpty(value) ? AsciiRamps.Standard : value;
        ScheduleDebouncedConversion();
    }

    public void SetAsciiColorMode(AsciiColorMode colorMode)
    {
        ActivePreset = null;
        AsciiColorMode = colorMode;
        if (SourceBytes is { Length: > 0 })
        {
            ScheduleDebouncedConversion();
        }
        else if (studioState.CurrentAscii is { } currentAscii)
        {
            var (plain, html) = MediaConversionService.BuildAsciiTextAndHtml(
                currentAscii.Grid, AsciiColorMode, LightBackground);
            var updated = currentAscii with
            {
                PlainText = plain,
                ColoredHtml = html,
                LightBackground = LightBackground
            };
            studioState.SetActiveCanvas(studioState.CurrentProjectMode, updated, studioState.CurrentPixel);
        }
    }

    public void SetCustomAsciiColor(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return;
        }

        CustomAsciiColor = hex.ToUpperInvariant();
        AsciiColorMode = AsciiColorMode.Custom;
        ActivePreset = null;
        if (SourceBytes is { Length: > 0 })
        {
            ScheduleDebouncedConversion();
        }
        else
        {
            NotifyChanged();
        }
    }

    public void SetPalette(Guid paletteId)
    {
        SelectedPaletteId = paletteId;
        var colors = ActivePaletteColors;
        if (colors.Length > 0)
        {
            studioState.SetPrimaryColor(colors[0]);
        }
        ScheduleDebouncedConversion();
    }

    public void SetDithering(bool enabled)
    {
        ApplyDithering = enabled;
        ScheduleDebouncedConversion();
    }

    public void ScheduleDebouncedConversion()
    {
        if (SourceBytes is null || SourceBytes.Length == 0)
        {
            return;
        }

        _ = DebounceAndConvertAsync(StartConversionRequest());
    }

    private async Task DebounceAndConvertAsync(CancellationTokenSource request)
    {
        try
        {
            await Task.Delay(120, request.Token);
            await RunConversionCoreAsync(request);
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested)
        {
        }
        finally
        {
            CompleteConversionRequest(request);
        }
    }

    public Task RunConversionAsync(CancellationToken token)
    {
        if (SourceBytes is null || SourceBytes.Length == 0)
        {
            return Task.CompletedTask;
        }

        return RunConversionRequestAsync(StartConversionRequest(token));
    }

    private async Task RunConversionRequestAsync(CancellationTokenSource request)
    {
        try
        {
            await RunConversionCoreAsync(request);
        }
        finally
        {
            CompleteConversionRequest(request);
        }
    }

    private async Task RunConversionCoreAsync(CancellationTokenSource request)
    {
        var token = request.Token;
        var bytes = SourceBytes;
        if (!IsCurrentConversion(request) || token.IsCancellationRequested ||
            bytes is null || bytes.Length == 0)
        {
            return;
        }

        IsConverting = true;
        LastError = null;
        NotifyChanged();

        try
        {
            var mode = studioState.CurrentProjectMode;
            if (mode == ProjectMode.Ascii)
            {
                var ramp = CurrentRamp;
                var targetWidth = AsciiWidth;
                var invertBrightness = InvertBrightness;
                var colorMode = AsciiColorMode;
                var fontAspectRatio = FontAspectRatio;
                var brightness = Brightness;
                var contrast = Contrast;
                var lightBackground = LightBackground;
                var edgeAware = EdgeAware;
                var customColor = CustomAsciiColor;
                var result = await Task.Run(
                    () => conversionService.ConvertToAsciiAsync(
                        bytes,
                        targetWidth: targetWidth,
                        characterRamp: ramp,
                        invertBrightness: invertBrightness,
                        colorMode: colorMode,
                        fontAspectRatio: fontAspectRatio,
                        brightness: brightness,
                        contrast: contrast,
                        lightBackground: lightBackground,
                        edgeAware: edgeAware,
                        customColor: customColor,
                        ct: token),
                    token);

                if (IsCurrentConversion(request) && !token.IsCancellationRequested)
                {
                    studioState.SetActiveCanvas(mode, result, studioState.CurrentPixel);
                    studioState.MarkDirty();
                }
            }
            else
            {
                var palette = ActivePaletteColors.ToArray();
                var gridSize = PixelGridSize;
                var applyDithering = ApplyDithering;
                var brightness = Brightness;
                var contrast = Contrast;
                var invertBrightness = InvertBrightness;
                var result = await Task.Run(
                    () => conversionService.ConvertToPixelArtAsync(
                        bytes,
                        gridSize: gridSize,
                        hexPalette: palette,
                        applyDithering: applyDithering,
                        brightness: brightness,
                        contrast: contrast,
                        invertBrightness: invertBrightness,
                        ct: token),
                    token);

                if (IsCurrentConversion(request) && !token.IsCancellationRequested)
                {
                    studioState.SetActiveCanvas(mode, studioState.CurrentAscii, result);
                    studioState.MarkDirty();
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (IsCurrentConversion(request))
            {
                LastError = ex.Message;
            }
        }
        finally
        {
            if (IsCurrentConversion(request))
            {
                IsConverting = false;
                NotifyChanged();
            }
        }
    }

    public static string MatchRampPreset(string ramp)
    {
        if (ramp == AsciiRamps.Standard) return "Standard";
        if (ramp == AsciiRamps.Dense) return "Dense";
        if (ramp == AsciiRamps.Blocks) return "Blocks";
        if (ramp == AsciiRamps.Minimal) return "Minimal";
        return "Custom";
    }

    public static string ResolveRamp(string preset) => preset switch
    {
        "Dense" => AsciiRamps.Dense,
        "Blocks" => AsciiRamps.Blocks,
        "Minimal" => AsciiRamps.Minimal,
        _ => AsciiRamps.Standard
    };

    private CancellationTokenSource StartConversionRequest(CancellationToken externalToken = default)
    {
        var previous = _conversionCts;
        _conversionCts = null;
        previous?.Cancel();

        _conversionCts = externalToken.CanBeCanceled
            ? CancellationTokenSource.CreateLinkedTokenSource(externalToken)
            : new CancellationTokenSource();
        return _conversionCts;
    }

    private bool IsCurrentConversion(CancellationTokenSource request)
        => ReferenceEquals(_conversionCts, request);

    private void CompleteConversionRequest(CancellationTokenSource request)
    {
        if (IsCurrentConversion(request))
        {
            _conversionCts = null;
            if (IsConverting)
            {
                IsConverting = false;
                NotifyChanged();
            }
        }

        request.Dispose();
    }

    private void CancelPendingConversion()
    {
        var pending = _conversionCts;
        _conversionCts = null;
        pending?.Cancel();
        if (IsConverting)
        {
            IsConverting = false;
            NotifyChanged();
        }
    }

    private static bool IsGif(byte[] bytes, string? fileName)
    {
        return string.Equals(Path.GetExtension(fileName), ".gif", StringComparison.OrdinalIgnoreCase) ||
               (bytes.Length >= 6 &&
                bytes[0] == (byte)'G' &&
                bytes[1] == (byte)'I' &&
                bytes[2] == (byte)'F' &&
                bytes[3] == (byte)'8' &&
                (bytes[4] == (byte)'7' || bytes[4] == (byte)'9') &&
                bytes[5] == (byte)'a');
    }

    private static bool IsSupportedImage(byte[] bytes)
    {
        var isPng = bytes.Length >= 8 &&
                    bytes[0] == 0x89 &&
                    bytes[1] == (byte)'P' &&
                    bytes[2] == (byte)'N' &&
                    bytes[3] == (byte)'G' &&
                    bytes[4] == 0x0D &&
                    bytes[5] == 0x0A &&
                    bytes[6] == 0x1A &&
                    bytes[7] == 0x0A;
        var isJpeg = bytes.Length >= 3 &&
                     bytes[0] == 0xFF &&
                     bytes[1] == 0xD8 &&
                     bytes[2] == 0xFF;
        var isWebp = bytes.Length >= 12 &&
                     bytes[0] == (byte)'R' &&
                     bytes[1] == (byte)'I' &&
                     bytes[2] == (byte)'F' &&
                     bytes[3] == (byte)'F' &&
                     bytes[8] == (byte)'W' &&
                     bytes[9] == (byte)'E' &&
                     bytes[10] == (byte)'B' &&
                     bytes[11] == (byte)'P';

        return isPng || isJpeg || isWebp;
    }

    private static string? BuildPreviewDataUrl(byte[]? bytes)
    {
        if (bytes is null || bytes.Length == 0)
        {
            return null;
        }

        var mime = "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
        {
            mime = "image/jpeg";
        }
        else if (bytes.Length >= 12 && bytes[0] == 'R' && bytes[1] == 'I' && bytes[2] == 'F' && bytes[3] == 'F' &&
                 bytes[8] == 'W' && bytes[9] == 'E' && bytes[10] == 'B' && bytes[11] == 'P')
        {
            mime = "image/webp";
        }

        return $"data:{mime};base64,{Convert.ToBase64String(bytes)}";
    }

    private void NotifyChanged() => OnChange?.Invoke();

    public void Dispose() => CancelPendingConversion();
}
