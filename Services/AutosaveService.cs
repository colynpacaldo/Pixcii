using System.Text.Json;
using Microsoft.JSInterop;
using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public sealed record RecoveryFrameDto(
    int OrderIndex,
    string? AsciiContent,
    int DurationMs
);

public sealed record RecoveryDraft(
    Guid? ProjectId,
    string ProjectName,
    string AuthorName,
    bool IsPublic,
    ProjectMode Mode,
    int Fps,
    int Width,
    int Height,
    string PaletteName,
    string CharacterRamp,
    AsciiColorMode AsciiColorMode,
    int ActiveFrameIndex,
    string? CanvasAsciiJson,
    string? CanvasPixelJson,
    List<RecoveryFrameDto> Frames,
    DateTime SavedAtUtc,
    bool LightBackground = false,
    double FontAspectRatio = 0.50,
    bool EdgeAware = false,
    Guid? OwnerId = null
);

/// <summary>
/// Drives debounced browser crash-recovery drafts and DB autosave for saved projects
/// whenever <see cref="StudioStateService.HasUnsavedChanges"/> is true.
/// </summary>
public sealed class AutosaveService : IDisposable
{
    private const string StorageKey = "pixcii:recovery-draft:v1";
    private const int DraftDebounceMs = 1200;
    private const int DbAutosaveDebounceMs = 5000;

    private static readonly JsonSerializerOptions JsonOpts = new(JsonSerializerDefaults.Web);

    private readonly StudioStateService _studioState;
    private readonly StudioConversionService _conversionService;
    private readonly ProjectService _projectService;
    private readonly UserSessionService _userSession;
    private readonly IJSRuntime _js;
    private readonly SemaphoreSlim _dbLock = new(1, 1);

    private CancellationTokenSource? _draftCts;
    private CancellationTokenSource? _dbAutosaveCts;
    private bool _circuitReady;
    private bool _isDisposed;

    public AutosaveService(
        StudioStateService studioState,
        StudioConversionService conversionService,
        ProjectService projectService,
        UserSessionService userSession,
        IJSRuntime js)
    {
        _studioState = studioState;
        _conversionService = conversionService;
        _projectService = projectService;
        _userSession = userSession;
        _js = js;

        _studioState.OnChange += HandleStudioStateChanged;
    }

    public event Action? OnStatusChanged;

    public bool IsAutosaving { get; private set; }
    public DateTime? LastAutosavedAtUtc { get; private set; }

    public void MarkCircuitReady()
    {
        _circuitReady = true;
    }

    private void HandleStudioStateChanged()
    {
        if (_isDisposed || !_circuitReady)
        {
            return;
        }

        if (!_studioState.HasUnsavedChanges)
        {
            CancelPendingTimers();
            _ = ClearDraftAsync();
            return;
        }

        if (_studioState.IsPlaying)
        {
            return;
        }

        ScheduleDraftSave();

        if (_studioState.LoadedProjectId.HasValue)
        {
            ScheduleDbAutosave();
        }
    }

    private void ScheduleDraftSave()
    {
        _draftCts?.Cancel();
        _draftCts?.Dispose();
        _draftCts = new CancellationTokenSource();
        var token = _draftCts.Token;
        _ = RunDebouncedDraftSaveAsync(token);
    }

    private void ScheduleDbAutosave()
    {
        _dbAutosaveCts?.Cancel();
        _dbAutosaveCts?.Dispose();
        _dbAutosaveCts = new CancellationTokenSource();
        var token = _dbAutosaveCts.Token;
        _ = RunDebouncedDbAutosaveAsync(token);
    }

    private async Task RunDebouncedDraftSaveAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(DraftDebounceMs, token);
            if (!_studioState.HasUnsavedChanges || _isDisposed)
            {
                return;
            }

            var draft = BuildDraft();
            var json = JsonSerializer.Serialize(draft, JsonOpts);
            await _js.InvokeVoidAsync("pixciiStorage.setItem", token, StorageKey, json);
        }
        catch (OperationCanceledException)
        {
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    private async Task RunDebouncedDbAutosaveAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(DbAutosaveDebounceMs, token);
            if (!_studioState.HasUnsavedChanges || !_studioState.LoadedProjectId.HasValue || _isDisposed)
            {
                return;
            }

            await _dbLock.WaitAsync(token);
            try
            {
                if (!_studioState.HasUnsavedChanges || _studioState.LoadedProjectId is not { } projectId)
                {
                    return;
                }

                var currentUser = await _userSession.GetCurrentUserAsync();
                if (currentUser is null || _studioState.LoadedProjectOwnerId != currentUser.Id)
                {
                    return;
                }

                IsAutosaving = true;
                OnStatusChanged?.Invoke();

                var framesToSave = BuildFramesForPersistence();
                await _projectService.UpdateProjectMetadataAsync(
                    projectId,
                    currentUser.Id,
                    _studioState.ProjectName,
                    currentUser.DisplayName,
                    _studioState.CurrentProjectMode,
                    _studioState.CanvasWidth,
                    _studioState.CanvasHeight,
                    _studioState.Fps,
                    _conversionService.SelectedPaletteName,
                    _conversionService.CurrentRamp,
                    _studioState.IsPublic,
                    token);

                await _projectService.SaveFramesAsync(projectId, currentUser.Id, framesToSave, token);

                LastAutosavedAtUtc = DateTime.UtcNow;
                _studioState.MarkSaved();
                await ClearDraftAsync();
            }
            finally
            {
                IsAutosaving = false;
                _dbLock.Release();
                OnStatusChanged?.Invoke();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (JSDisconnectedException)
        {
        }
        catch (Exception)
        {
            // Keep dirty state and localStorage recovery draft intact if DB autosave fails.
        }
    }

    public async Task<RecoveryDraft?> GetPendingDraftAsync()
    {
        try
        {
            var json = await _js.InvokeAsync<string?>("pixciiStorage.getItem", StorageKey);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonSerializer.Deserialize<RecoveryDraft>(json, JsonOpts);
        }
        catch
        {
            return null;
        }
    }

    public async Task FlushDraftAsync()
    {
        if (!_studioState.HasUnsavedChanges || _isDisposed)
        {
            return;
        }

        try
        {
            var draft = BuildDraft();
            var json = JsonSerializer.Serialize(draft, JsonOpts);
            await _js.InvokeVoidAsync("pixciiStorage.setItem", StorageKey, json);
        }
        catch
        {
        }
    }

    public async Task ClearDraftAsync()
    {
        try
        {
            await _js.InvokeVoidAsync("pixciiStorage.removeItem", StorageKey);
        }
        catch (JSDisconnectedException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void ApplyRecoveryDraft(RecoveryDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);

        _studioState.ResetForNewProject();
        _studioState.SetLoadedProjectId(draft.ProjectId, draft.OwnerId);
        _studioState.SetFps(Math.Clamp(draft.Fps, 1, 24));
        _studioState.SetProjectMetadata(
            draft.ProjectName,
            draft.Width,
            draft.Height,
            draft.Fps,
            draft.Mode,
            draft.AuthorName,
            draft.IsPublic);

        _conversionService.ApplyLoadedProjectSettings(
            draft.Width,
            draft.Height,
            draft.CharacterRamp,
            draft.PaletteName,
            sourceBytes: null,
            sourceFileName: $"{draft.ProjectName} (recovered)",
            asciiColorMode: draft.AsciiColorMode,
            lightBackground: draft.LightBackground,
            fontAspectRatio: draft.FontAspectRatio,
            edgeAware: draft.EdgeAware);

        var frames = draft.Frames
            .OrderBy(f => f.OrderIndex)
            .Select(f => new ArtFrame
            {
                Id = Guid.NewGuid(),
                StudioProjectId = draft.ProjectId ?? Guid.Empty,
                OrderIndex = f.OrderIndex,
                AsciiContent = f.AsciiContent,
                PixelDataBase64 = null,
                DurationMs = f.DurationMs
            })
            .ToList();

        if (frames.Count > 0)
        {
            _studioState.ReplaceFrames(frames, recordUndo: false, activeFrameIndex: draft.ActiveFrameIndex);
        }

        AsciiResult? restoredAscii = null;
        PixelArtResult? restoredPixel = null;

        if (draft.Mode == ProjectMode.Ascii && !string.IsNullOrWhiteSpace(draft.CanvasAsciiJson))
        {
            restoredAscii = FrameSerialization.DeserializeAscii(
                draft.CanvasAsciiJson,
                MediaConversionService.BuildAsciiTextAndHtml,
                draft.AsciiColorMode);
        }
        else if (draft.Mode == ProjectMode.PixelArt && !string.IsNullOrWhiteSpace(draft.CanvasPixelJson))
        {
            var grid = FrameSerialization.DeserializePixelGrid(draft.CanvasPixelJson);
            if (grid is not null)
            {
                restoredPixel = MediaConversionService.CreatePixelArtFromHexGrid(grid);
            }
        }

        if (restoredAscii is not null || restoredPixel is not null)
        {
            _studioState.SetActiveCanvas(draft.Mode, restoredAscii, restoredPixel);
        }

        _studioState.MarkDirty();
    }

    private RecoveryDraft BuildDraft()
    {
        var canvasAsciiJson = _studioState.CurrentAscii is not null
            ? FrameSerialization.SerializeAscii(_studioState.CurrentAscii, _conversionService.AsciiColorMode)
            : null;
        var canvasPixelJson = _studioState.CurrentPixel is not null
            ? FrameSerialization.SerializePixelGrid(_studioState.CurrentPixel.HexGrid)
            : null;

        var frames = _studioState.Frames
            .Select(f => new RecoveryFrameDto(f.OrderIndex, f.AsciiContent, f.DurationMs))
            .ToList();

        return new RecoveryDraft(
            ProjectId: _studioState.LoadedProjectId,
            ProjectName: _studioState.ProjectName,
            AuthorName: _studioState.AuthorName,
            IsPublic: _studioState.IsPublic,
            Mode: _studioState.CurrentProjectMode,
            Fps: _studioState.Fps,
            Width: _studioState.CanvasWidth,
            Height: _studioState.CanvasHeight,
            PaletteName: _conversionService.SelectedPaletteName,
            CharacterRamp: _conversionService.CurrentRamp,
            AsciiColorMode: _conversionService.AsciiColorMode,
            ActiveFrameIndex: _studioState.ActiveFrameIndex,
            CanvasAsciiJson: canvasAsciiJson,
            CanvasPixelJson: canvasPixelJson,
            Frames: frames,
            SavedAtUtc: DateTime.UtcNow,
            LightBackground: _conversionService.LightBackground,
            FontAspectRatio: _conversionService.FontAspectRatio,
            EdgeAware: _conversionService.EdgeAware,
            OwnerId: _studioState.LoadedProjectOwnerId);
    }

    private List<ArtFrame> BuildFramesForPersistence()
    {
        if (_studioState.Frames.Count > 0)
        {
            return _studioState.Frames.ToList();
        }

        var durationMs = Math.Max(40, 1000 / _studioState.Fps);
        if (_studioState.CurrentProjectMode == ProjectMode.Ascii && _studioState.CurrentAscii is not null)
        {
            return [FrameSerialization.ToArtFrame(_studioState.CurrentAscii, 0, durationMs)];
        }
        if (_studioState.CurrentProjectMode == ProjectMode.PixelArt && _studioState.CurrentPixel is not null)
        {
            return [FrameSerialization.ToPixelArtFrame(_studioState.CurrentPixel.HexGrid, 0, durationMs)];
        }
        return [];
    }

    private void CancelPendingTimers()
    {
        _draftCts?.Cancel();
        _draftCts?.Dispose();
        _draftCts = null;

        _dbAutosaveCts?.Cancel();
        _dbAutosaveCts?.Dispose();
        _dbAutosaveCts = null;
    }

    public void Dispose()
    {
        _isDisposed = true;
        _studioState.OnChange -= HandleStudioStateChanged;
        CancelPendingTimers();
        _dbLock.Dispose();
    }
}
