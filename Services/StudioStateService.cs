using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public sealed class StudioStateService(UndoService undoService)
{
    public event Action? OnChange;
    public event Action<int>? OnFrameSelected;
    public event Action? OnStateRestored;
    public event Action? OnTogglePlaybackRequested;

    private Func<Task>? _saveHandler;
    private Func<Task>? _newProjectHandler;
    private Func<Task>? _deleteProjectHandler;

    private readonly List<ArtFrame> _frames = [];

    public Guid? LoadedProjectId { get; private set; }
    public Guid? LoadedProjectOwnerId { get; private set; }
    public WorkspaceMode ActiveWorkspaceMode { get; private set; } = WorkspaceMode.Convert;
    public bool QuickPaintEnabled { get; private set; }
    public bool ToolRailExpanded { get; private set; }
    public StudioTool ActiveTool { get; private set; } = StudioTool.Pencil;
    public string ProjectName { get; private set; } = "Untitled Sprite";
    public string AuthorName { get; private set; } = string.Empty;
    public bool IsPublic { get; private set; }
    public int CanvasWidth { get; private set; } = 64;
    public int CanvasHeight { get; private set; } = 32;
    public string PrimaryColor { get; private set; } = "#E5A030";
    public char ActiveAsciiGlyph { get; private set; } = '@';
    public int ZoomPercent { get; private set; } = 100;
    public bool ShowGrid { get; private set; } = true;
    public bool HasUnsavedChanges { get; private set; }

    /// <summary>
    /// Incremented when C# updates canvas pixel/glyph data from outside the JS canvas editor
    /// (conversions, frame changes, undo/redo, clear, or project loads).
    /// </summary>
    public long CanvasRevision { get; private set; }

    // Live Canvas Snapshot (used by Export & Save when timeline is empty)
    public ProjectMode CurrentProjectMode { get; private set; } = ProjectMode.Ascii;
    public AsciiResult? CurrentAscii { get; private set; }
    public PixelArtResult? CurrentPixel { get; private set; }

    // Animation Timeline State
    public IReadOnlyList<ArtFrame> Frames => _frames;
    public int ActiveFrameIndex { get; private set; } = -1;
    public int Fps { get; private set; } = 8;
    public bool IsPlaying { get; private set; }
    public bool OnionSkinningEnabled { get; private set; }

    public ArtFrame? ActiveFrame =>
        ActiveFrameIndex >= 0 && ActiveFrameIndex < _frames.Count
            ? _frames[ActiveFrameIndex]
            : null;

    public ArtFrame? PreviousFrame =>
        ActiveFrameIndex > 0 && ActiveFrameIndex - 1 < _frames.Count
            ? _frames[ActiveFrameIndex - 1]
            : null;

    public void SelectTool(StudioTool tool)
    {
        ActiveTool = tool;
        NotifyStateChanged();
    }

    public void SetWorkspaceMode(WorkspaceMode mode)
    {
        ActiveWorkspaceMode = mode;
        QuickPaintEnabled = mode == WorkspaceMode.Editor;
        NotifyStateChanged();
    }

    public void SetQuickPaintEnabled(bool enabled)
    {
        if (QuickPaintEnabled != enabled)
        {
            QuickPaintEnabled = enabled;
            NotifyStateChanged();
        }
    }

    public void ToggleToolRail()
    {
        ToolRailExpanded = !ToolRailExpanded;
        NotifyStateChanged();
    }

    public void SetLoadedProjectId(Guid? projectId, Guid? ownerId = null)
    {
        if (LoadedProjectId != projectId || LoadedProjectOwnerId != ownerId)
        {
            LoadedProjectId = projectId;
            LoadedProjectOwnerId = ownerId;
            NotifyStateChanged();
        }
    }

    public void SetMode(ProjectMode mode)
    {
        CurrentProjectMode = mode;
        CanvasRevision++;
        NotifyStateChanged();
    }

    public void SetActiveGlyph(char glyph)
    {
        ActiveAsciiGlyph = glyph;
        NotifyStateChanged();
    }

    public void SetPrimaryColor(string hex)
    {
        PrimaryColor = hex;
        NotifyStateChanged();
    }

    public void ToggleGrid()
    {
        ShowGrid = !ShowGrid;
        NotifyStateChanged();
    }

    public void SetZoom(int zoomPercent)
    {
        ZoomPercent = Math.Clamp(zoomPercent, 40, 250);
        NotifyStateChanged();
    }

    public void SetShowGrid(bool showGrid)
    {
        ShowGrid = showGrid;
        NotifyStateChanged();
    }

    public void SetActiveCanvas(ProjectMode mode, AsciiResult? ascii, PixelArtResult? pixel, bool bumpCanvasRevision = true)
    {
        CurrentProjectMode = mode;
        CurrentAscii = ascii;
        CurrentPixel = pixel;

        CanvasWidth = mode == ProjectMode.Ascii
            ? ascii?.Columns ?? CanvasWidth
            : pixel?.Width ?? CanvasWidth;
        CanvasHeight = mode == ProjectMode.Ascii
            ? ascii?.Rows ?? CanvasHeight
            : pixel?.Height ?? CanvasHeight;

        if (bumpCanvasRevision)
        {
            CanvasRevision++;
        }

        NotifyStateChanged();
    }

    public void SetProjectMetadata(
        string title,
        int width,
        int height,
        int fps,
        ProjectMode mode,
        string? authorName = null,
        bool? isPublic = null)
    {
        ProjectName = title;
        if (authorName is not null)
        {
            AuthorName = authorName;
        }
        if (isPublic.HasValue)
        {
            IsPublic = isPublic.Value;
        }
        CanvasWidth = width;
        CanvasHeight = height;
        Fps = Math.Clamp(fps, 1, 24);
        CurrentProjectMode = mode;
        NotifyStateChanged();
    }

    public void ResetForNewProject()
    {
        undoService.Clear();
        _frames.Clear();
        LoadedProjectId = null;
        LoadedProjectOwnerId = null;
        ActiveFrameIndex = -1;
        IsPlaying = false;
        Fps = 8;
        ZoomPercent = 100;
        ActiveTool = StudioTool.Pencil;
        ActiveAsciiGlyph = '@';
        PrimaryColor = "#E5A030";
        OnionSkinningEnabled = false;
        ActiveWorkspaceMode = WorkspaceMode.Convert;
        QuickPaintEnabled = false;
        HasUnsavedChanges = false;
        CurrentProjectMode = ProjectMode.Ascii;
        CurrentAscii = null;
        CurrentPixel = null;
        ProjectName = "Untitled Sprite";
        AuthorName = string.Empty;
        IsPublic = false;
        CanvasWidth = 64;
        CanvasHeight = 32;
        CanvasRevision++;
        NotifyStateChanged();
    }

    public void MarkDirty()
    {
        if (!HasUnsavedChanges)
        {
            HasUnsavedChanges = true;
            NotifyStateChanged();
        }
    }

    public void MarkSaved()
    {
        if (HasUnsavedChanges)
        {
            HasUnsavedChanges = false;
            NotifyStateChanged();
        }
    }

    public void RegisterSaveHandler(Func<Task>? handler) => _saveHandler = handler;

    public Task RequestSaveAsync() => _saveHandler?.Invoke() ?? Task.CompletedTask;

    public void RegisterNewProjectHandler(Func<Task>? handler) => _newProjectHandler = handler;

    public Task RequestNewProjectAsync() => _newProjectHandler?.Invoke() ?? Task.CompletedTask;

    public void RegisterDeleteProjectHandler(Func<Task>? handler) => _deleteProjectHandler = handler;

    public Task RequestDeleteProjectAsync() => _deleteProjectHandler?.Invoke() ?? Task.CompletedTask;

    // -------------------------------------------------------------------------
    // Canvas Edit & Unified Undo/Redo Actions
    // -------------------------------------------------------------------------

    public void ApplyCanvasCommit(
        ProjectMode mode,
        int cols,
        int rows,
        string[]? glyphs,
        string[] colors,
        AsciiColorMode asciiColorMode)
    {
        if (cols <= 0 || rows <= 0 || colors.Length == 0)
        {
            return;
        }

        CaptureUndoSnapshot();

        if (mode == ProjectMode.Ascii)
        {
            var isLightBg = CurrentAscii?.LightBackground ?? false;
            var defaultHex = isLightBg ? "#181818" : "#EAE6DF";
            var grid = new AsciiCell[rows, cols];
            var idx = 0;
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    var ch = glyphs is not null && idx < glyphs.Length && glyphs[idx].Length > 0
                        ? glyphs[idx][0]
                        : ' ';
                    var hex = idx < colors.Length && !string.IsNullOrWhiteSpace(colors[idx])
                        ? colors[idx]
                        : defaultHex;
                    grid[r, c] = new AsciiCell(ch, hex);
                    idx++;
                }
            }

            var effectiveColorMode = asciiColorMode;
            var (plainText, coloredHtml) = MediaConversionService.BuildAsciiTextAndHtml(grid, effectiveColorMode, isLightBg);
            CurrentAscii = new AsciiResult(cols, rows, plainText, coloredHtml, grid, isLightBg);
            CurrentProjectMode = ProjectMode.Ascii;
            CanvasWidth = cols;
            CanvasHeight = rows;

            if (ActiveFrame is { } active)
            {
                active.AsciiContent = FrameSerialization.SerializeAscii(CurrentAscii, effectiveColorMode);
                active.PixelDataBase64 = null;
            }
        }
        else
        {
            var hexGrid = new string[rows, cols];
            var idx = 0;
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    hexGrid[r, c] = idx < colors.Length ? colors[idx] ?? string.Empty : string.Empty;
                    idx++;
                }
            }

            CurrentPixel = MediaConversionService.CreatePixelArtFromHexGrid(hexGrid);
            CurrentProjectMode = ProjectMode.PixelArt;
            CanvasWidth = cols;
            CanvasHeight = rows;

            if (ActiveFrame is { } active)
            {
                active.AsciiContent = FrameSerialization.SerializePixelGrid(hexGrid);
                active.PixelDataBase64 = null;
            }
        }

        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void ClearActiveCanvas(AsciiColorMode asciiColorMode)
    {
        if (CurrentProjectMode == ProjectMode.Ascii && CurrentAscii is not null)
        {
            CaptureUndoSnapshot();
            var isLightBg = CurrentAscii.LightBackground;
            var defaultHex = isLightBg ? "#181818" : "#EAE6DF";
            var rows = CurrentAscii.Rows;
            var cols = CurrentAscii.Columns;
            var cleared = new AsciiCell[rows, cols];
            for (var r = 0; r < rows; r++)
            {
                for (var c = 0; c < cols; c++)
                {
                    cleared[r, c] = new AsciiCell(' ', defaultHex);
                }
            }

            var (plain, html) = MediaConversionService.BuildAsciiTextAndHtml(cleared, asciiColorMode, isLightBg);
            CurrentAscii = CurrentAscii with { PlainText = plain, ColoredHtml = html, Grid = cleared };
            if (ActiveFrame is { } active)
            {
                active.AsciiContent = FrameSerialization.SerializeAscii(CurrentAscii, asciiColorMode);
                active.PixelDataBase64 = null;
            }

            HasUnsavedChanges = true;
            CanvasRevision++;
            NotifyStateChanged();
        }
        else if (CurrentProjectMode == ProjectMode.PixelArt && CurrentPixel is not null)
        {
            CaptureUndoSnapshot();
            var cleared = new string[CurrentPixel.Height, CurrentPixel.Width];
            for (var r = 0; r < CurrentPixel.Height; r++)
            {
                for (var c = 0; c < CurrentPixel.Width; c++)
                {
                    cleared[r, c] = string.Empty;
                }
            }

            CurrentPixel = MediaConversionService.CreatePixelArtFromHexGrid(cleared);
            if (ActiveFrame is { } active)
            {
                active.AsciiContent = FrameSerialization.SerializePixelGrid(cleared);
                active.PixelDataBase64 = null;
            }

            HasUnsavedChanges = true;
            CanvasRevision++;
            NotifyStateChanged();
        }
    }

    public void CaptureUndoSnapshot() => undoService.PushSnapshot(CreateUndoSnapshot());

    public bool Undo()
    {
        if (!undoService.TryUndo(CreateUndoSnapshot(), out var restored) || restored is null)
        {
            return false;
        }

        RestoreUndoSnapshot(restored);
        return true;
    }

    public bool Redo()
    {
        if (!undoService.TryRedo(CreateUndoSnapshot(), out var restored) || restored is null)
        {
            return false;
        }

        RestoreUndoSnapshot(restored);
        return true;
    }

    public StudioUndoSnapshot CreateUndoSnapshot() => new(
        CurrentProjectMode,
        CurrentAscii,
        CurrentPixel,
        _frames,
        ActiveFrameIndex,
        Fps);

    private void RestoreUndoSnapshot(StudioUndoSnapshot snapshot)
    {
        IsPlaying = false;
        CurrentProjectMode = snapshot.Mode;
        CurrentAscii = snapshot.Ascii;
        CurrentPixel = snapshot.Pixel;
        Fps = Math.Clamp(snapshot.Fps, 1, 24);

        _frames.Clear();
        _frames.AddRange(snapshot.Frames);
        NormalizeOrderIndices();
        ActiveFrameIndex = _frames.Count == 0
            ? -1
            : Math.Clamp(snapshot.ActiveFrameIndex, 0, _frames.Count - 1);

        CanvasWidth = CurrentProjectMode == ProjectMode.Ascii
            ? CurrentAscii?.Columns ?? CanvasWidth
            : CurrentPixel?.Width ?? CanvasWidth;
        CanvasHeight = CurrentProjectMode == ProjectMode.Ascii
            ? CurrentAscii?.Rows ?? CanvasHeight
            : CurrentPixel?.Height ?? CanvasHeight;

        HasUnsavedChanges = true;
        CanvasRevision++;
        NotifyStateChanged();
        OnStateRestored?.Invoke();
    }

    // -------------------------------------------------------------------------
    // Frame Management Actions
    // -------------------------------------------------------------------------

    public void ClearFrames(bool recordUndo = true)
    {
        if (recordUndo && _frames.Count > 0)
        {
            CaptureUndoSnapshot();
        }

        _frames.Clear();
        ActiveFrameIndex = -1;
        IsPlaying = false;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void AddFrame(ArtFrame frame, bool recordUndo = true)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (recordUndo)
        {
            CaptureUndoSnapshot();
        }

        var insertAt = ActiveFrameIndex >= 0 ? ActiveFrameIndex + 1 : _frames.Count;
        frame.Id = frame.Id == Guid.Empty ? Guid.NewGuid() : frame.Id;
        frame.PixelDataBase64 = null;
        frame.DurationMs = Math.Max(40, 1000 / Fps);

        _frames.Insert(insertAt, frame);
        NormalizeOrderIndices();
        ActiveFrameIndex = insertAt;
        HasUnsavedChanges = true;

        NotifyStateChanged();
        OnFrameSelected?.Invoke(ActiveFrameIndex);
    }

    public void UpdateActiveFrameContent(string? asciiContent)
    {
        if (ActiveFrame is not { } current)
        {
            return;
        }

        current.AsciiContent = asciiContent;
        current.PixelDataBase64 = null;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void DuplicateFrame(int index, bool recordUndo = true)
    {
        if (index < 0 || index >= _frames.Count)
        {
            return;
        }

        if (recordUndo)
        {
            CaptureUndoSnapshot();
        }

        var source = _frames[index];
        var copy = new ArtFrame
        {
            Id = Guid.NewGuid(),
            StudioProjectId = source.StudioProjectId,
            AsciiContent = source.AsciiContent,
            PixelDataBase64 = null,
            DurationMs = source.DurationMs
        };

        _frames.Insert(index + 1, copy);
        NormalizeOrderIndices();
        ActiveFrameIndex = index + 1;
        HasUnsavedChanges = true;

        NotifyStateChanged();
        OnFrameSelected?.Invoke(ActiveFrameIndex);
    }

    public void DeleteFrame(int index, bool recordUndo = true)
    {
        if (index < 0 || index >= _frames.Count)
        {
            return;
        }

        if (recordUndo)
        {
            CaptureUndoSnapshot();
        }

        _frames.RemoveAt(index);
        NormalizeOrderIndices();
        HasUnsavedChanges = true;

        if (_frames.Count == 0)
        {
            IsPlaying = false;
            ActiveFrameIndex = -1;
        }
        else
        {
            ActiveFrameIndex = Math.Clamp(index, 0, _frames.Count - 1);
            OnFrameSelected?.Invoke(ActiveFrameIndex);
        }

        NotifyStateChanged();
    }

    public void MoveFrameLeft(int index, bool recordUndo = true)
    {
        if (index <= 0 || index >= _frames.Count)
        {
            return;
        }

        if (recordUndo)
        {
            CaptureUndoSnapshot();
        }

        (_frames[index - 1], _frames[index]) = (_frames[index], _frames[index - 1]);
        NormalizeOrderIndices();
        ActiveFrameIndex = index - 1;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void MoveFrameRight(int index, bool recordUndo = true)
    {
        if (index < 0 || index >= _frames.Count - 1)
        {
            return;
        }

        if (recordUndo)
        {
            CaptureUndoSnapshot();
        }

        (_frames[index], _frames[index + 1]) = (_frames[index + 1], _frames[index]);
        NormalizeOrderIndices();
        ActiveFrameIndex = index + 1;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void ReplaceFrames(IEnumerable<ArtFrame> frames, bool recordUndo = false, int? activeFrameIndex = null)
    {
        if (recordUndo)
        {
            CaptureUndoSnapshot();
        }

        _frames.Clear();
        _frames.AddRange(frames);
        NormalizeOrderIndices();
        ActiveFrameIndex = _frames.Count > 0
            ? Math.Clamp(activeFrameIndex ?? 0, 0, _frames.Count - 1)
            : -1;

        NotifyStateChanged();
        if (ActiveFrameIndex >= 0)
        {
            OnFrameSelected?.Invoke(ActiveFrameIndex);
        }
    }

    public void SelectFrame(int index)
    {
        if (index < 0 || index >= _frames.Count)
        {
            return;
        }

        ActiveFrameIndex = index;
        NotifyStateChanged();
        OnFrameSelected?.Invoke(ActiveFrameIndex);
    }

    public void StepForward()
    {
        if (_frames.Count == 0)
        {
            return;
        }

        ActiveFrameIndex = (ActiveFrameIndex + 1) % _frames.Count;
        NotifyStateChanged();
        OnFrameSelected?.Invoke(ActiveFrameIndex);
    }

    public void StepBackward()
    {
        if (_frames.Count == 0)
        {
            return;
        }

        ActiveFrameIndex = ActiveFrameIndex <= 0 ? _frames.Count - 1 : ActiveFrameIndex - 1;
        NotifyStateChanged();
        OnFrameSelected?.Invoke(ActiveFrameIndex);
    }

    public void SetFps(int fps)
    {
        Fps = Math.Clamp(fps, 1, 24);

        var durationMs = Math.Max(40, 1000 / Fps);
        foreach (var frame in _frames)
        {
            frame.DurationMs = durationMs;
        }

        if (_frames.Count > 0)
        {
            HasUnsavedChanges = true;
        }

        NotifyStateChanged();
    }

    public void SetPlaying(bool isPlaying)
    {
        IsPlaying = isPlaying && _frames.Count > 1;
        NotifyStateChanged();
    }

    public void RequestTogglePlayback() => OnTogglePlaybackRequested?.Invoke();

    public void ToggleOnionSkinning()
    {
        OnionSkinningEnabled = !OnionSkinningEnabled;
        NotifyStateChanged();
    }

    private void NormalizeOrderIndices()
    {
        for (var i = 0; i < _frames.Count; i++)
        {
            _frames[i].OrderIndex = i;
        }
    }

    private void NotifyStateChanged() => OnChange?.Invoke();
}
