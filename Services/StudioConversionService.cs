using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

/// <summary>
/// Manages source image buffers, ASCII/pixel conversion settings, debounced conversion runs,
/// and palette/ramp presets for the Studio workspace.
/// </summary>
public sealed class StudioConversionService(
    MediaConversionService conversionService,
    ProjectService projectService,
    StudioStateService studioState) : IDisposable
{
    public event Action? OnChange;

    private CancellationTokenSource? _debounceCts;

    public byte[]? SourceBytes { get; private set; }
    public string SourceFileName { get; private set; } = "sample-synthwave.png";

    public int AsciiWidth { get; private set; } = 64;
    public int PixelGridSize { get; private set; } = 32;
    public float Brightness { get; private set; } = 1.0f;
    public float Contrast { get; private set; } = 1.0f;
    public bool InvertBrightness { get; private set; }

    public string RampPreset { get; private set; } = "Standard";
    public string CustomRamp { get; private set; } = AsciiRamps.Standard;
    public AsciiColorMode AsciiColorMode { get; private set; } = AsciiColorMode.FullColorHtml;

    public IReadOnlyList<CustomPalette> Palettes { get; private set; } = [];
    public Guid SelectedPaletteId { get; private set; }
    public bool ApplyDithering { get; private set; }

    public bool IsConverting { get; private set; }
    public string? LastError { get; private set; }

    public bool HasModifiedConversionSettings =>
        Math.Abs(Brightness - 1.0f) > 0.01f ||
        Math.Abs(Contrast - 1.0f) > 0.01f ||
        InvertBrightness;

    public string[] ActivePaletteColors =>
        Palettes.FirstOrDefault(p => p.Id == SelectedPaletteId)?.HexColors
        ?? ["#0F380F", "#306230", "#8BAC0F", "#9BBC0F"];

    public string SelectedPaletteName =>
        Palettes.FirstOrDefault(p => p.Id == SelectedPaletteId)?.Name ?? "PICO-8";

    public string CurrentRamp => RampPreset == "Custom"
        ? (string.IsNullOrEmpty(CustomRamp) ? AsciiRamps.Standard : CustomRamp)
        : ResolveRamp(RampPreset);

    public async Task InitializePalettesAsync()
    {
        if (Palettes.Count > 0)
        {
            return;
        }

        Palettes = await projectService.GetPalettesAsync();
        if (Palettes.Count > 0)
        {
            var pico8 = Palettes.FirstOrDefault(p => p.Name == "PICO-8") ?? Palettes[0];
            SelectedPaletteId = pico8.Id;
        }

        NotifyChanged();
    }

    public void ResetForNewProject()
    {
        CancelDebounce();
        AsciiWidth = 64;
        PixelGridSize = 32;
        Brightness = 1.0f;
        Contrast = 1.0f;
        InvertBrightness = false;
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
        AsciiColorMode? asciiColorMode = null)
    {
        CancelDebounce();
        SourceBytes = sourceBytes;
        SourceFileName = sourceFileName;
        CustomRamp = string.IsNullOrWhiteSpace(characterRamp) ? AsciiRamps.Standard : characterRamp;
        RampPreset = MatchRampPreset(CustomRamp);
        AsciiWidth = Math.Clamp(width, 16, 160);
        PixelGridSize = Math.Clamp(Math.Max(width, height), 8, 128);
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

    public async Task LoadSampleImageAsync()
    {
        SourceBytes = MediaConversionService.CreateSampleArtworkPng(128);
        SourceFileName = "sample-synthwave.png";
        await RunConversionAsync(CancellationToken.None);
    }

    public async Task LoadUploadedImageAsync(byte[] bytes, string fileName)
    {
        SourceBytes = bytes;
        SourceFileName = fileName;
        await RunConversionAsync(CancellationToken.None);
        studioState.MarkDirty();
    }

    public async Task SwitchModeAsync(ProjectMode targetMode)
    {
        studioState.CaptureUndoSnapshot();
        studioState.ClearFrames(recordUndo: false);
        studioState.SetMode(targetMode);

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
        AsciiWidth = value;
        ScheduleDebouncedConversion();
    }

    public void SetPixelGridSize(int value)
    {
        PixelGridSize = value;
        ScheduleDebouncedConversion();
    }

    public void SetBrightness(float value)
    {
        Brightness = value;
        ScheduleDebouncedConversion();
    }

    public void SetContrast(float value)
    {
        Contrast = value;
        ScheduleDebouncedConversion();
    }

    public void SetInvertBrightness(bool value)
    {
        InvertBrightness = value;
        ScheduleDebouncedConversion();
    }

    public async Task ResetAdjustmentsAsync()
    {
        Brightness = 1.0f;
        Contrast = 1.0f;
        InvertBrightness = false;
        await RunConversionAsync(CancellationToken.None);
    }

    public void SetRampPreset(string preset)
    {
        RampPreset = preset;
        if (preset != "Custom")
        {
            CustomRamp = ResolveRamp(preset);
        }
        ScheduleDebouncedConversion();
    }

    public void SetCustomRamp(string value)
    {
        CustomRamp = string.IsNullOrEmpty(value) ? AsciiRamps.Standard : value;
        ScheduleDebouncedConversion();
    }

    public void SetAsciiColorMode(AsciiColorMode colorMode)
    {
        AsciiColorMode = colorMode;
        if (SourceBytes is { Length: > 0 })
        {
            ScheduleDebouncedConversion();
        }
        else if (studioState.CurrentAscii is { } currentAscii)
        {
            var (plain, html) = MediaConversionService.BuildAsciiTextAndHtml(currentAscii.Grid, AsciiColorMode);
            var updated = currentAscii with { PlainText = plain, ColoredHtml = html };
            studioState.SetActiveCanvas(studioState.CurrentProjectMode, updated, studioState.CurrentPixel);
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

        CancelDebounce();
        _debounceCts = new CancellationTokenSource();
        var token = _debounceCts.Token;
        _ = DebounceAndConvertAsync(token);
    }

    private async Task DebounceAndConvertAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(120, token);
            await RunConversionAsync(token);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public async Task RunConversionAsync(CancellationToken token)
    {
        if (SourceBytes is null || SourceBytes.Length == 0)
        {
            return;
        }

        IsConverting = true;
        LastError = null;
        NotifyChanged();

        try
        {
            var bytes = SourceBytes;
            var mode = studioState.CurrentProjectMode;
            if (mode == ProjectMode.Ascii)
            {
                var ramp = CurrentRamp;
                var result = await Task.Run(
                    () => conversionService.ConvertToAsciiAsync(
                        bytes,
                        targetWidth: AsciiWidth,
                        characterRamp: ramp,
                        invertBrightness: InvertBrightness,
                        colorMode: AsciiColorMode,
                        brightness: Brightness,
                        contrast: Contrast,
                        ct: token),
                    token);

                if (!token.IsCancellationRequested)
                {
                    studioState.SetActiveCanvas(mode, result, studioState.CurrentPixel);
                }
            }
            else
            {
                var palette = ActivePaletteColors;
                var result = await Task.Run(
                    () => conversionService.ConvertToPixelArtAsync(
                        bytes,
                        gridSize: PixelGridSize,
                        hexPalette: palette,
                        applyDithering: ApplyDithering,
                        brightness: Brightness,
                        contrast: Contrast,
                        invertBrightness: InvertBrightness,
                        ct: token),
                    token);

                if (!token.IsCancellationRequested)
                {
                    studioState.SetActiveCanvas(mode, studioState.CurrentAscii, result);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
        finally
        {
            IsConverting = false;
            NotifyChanged();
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

    private void CancelDebounce()
    {
        _debounceCts?.Cancel();
        _debounceCts?.Dispose();
        _debounceCts = null;
    }

    private void NotifyChanged() => OnChange?.Invoke();

    public void Dispose() => CancelDebounce();
}
