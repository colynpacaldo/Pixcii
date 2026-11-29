using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public sealed class StudioStateService
{
    public event Action? OnChange;
    public event Action<int>? OnFrameSelected;
    private Func<Task>? _saveHandler;
    private Func<Task>? _newProjectHandler;
    private Func<Task>? _deleteProjectHandler;

    private readonly List<ArtFrame> _frames = [];

    public Guid? LoadedProjectId { get; private set; }
    public bool QuickPaintEnabled { get; private set; }
    public bool ToolRailExpanded { get; private set; }
    public StudioTool ActiveTool { get; private set; } = StudioTool.Pencil;
    public CanvasMetadata Metadata { get; private set; } = new("Untitled Sprite", 64, 32, 8, CanvasMode.Ascii);
    public string PrimaryColor { get; private set; } = "#E5A030";
    public char ActiveAsciiGlyph { get; private set; } = '@';
    public int ZoomPercent { get; private set; } = 100;
    public bool ShowGrid { get; private set; } = true;
    public bool HasUnsavedChanges { get; private set; }

    // Live Canvas Snapshot (used by Export when timeline is empty)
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

    public void SetLoadedProjectId(Guid? projectId)
    {
        if (LoadedProjectId != projectId)
        {
            LoadedProjectId = projectId;
            NotifyStateChanged();
        }
    }

    public void SetMode(CanvasMode mode)
    {
        Metadata = Metadata with { Mode = mode };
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

    public void SetActiveCanvas(ProjectMode mode, AsciiResult? ascii, PixelArtResult? pixel)
    {
        CurrentProjectMode = mode;
        CurrentAscii = ascii;
        CurrentPixel = pixel;

        var width = mode == ProjectMode.Ascii
            ? ascii?.Columns ?? Metadata.Width
            : pixel?.Width ?? Metadata.Width;
        var height = mode == ProjectMode.Ascii
            ? ascii?.Rows ?? Metadata.Height
            : pixel?.Height ?? Metadata.Height;

        Metadata = Metadata with
        {
            Width = width,
            Height = height,
            Fps = Fps,
            Mode = mode == ProjectMode.Ascii ? CanvasMode.Ascii : CanvasMode.Pixel
        };

        NotifyStateChanged();
    }

    public void SetProjectMetadata(string title, int width, int height, int fps, CanvasMode mode)
    {
        Metadata = new CanvasMetadata(title, width, height, Math.Clamp(fps, 1, 24), mode);
        NotifyStateChanged();
    }

    public void ResetForNewProject()
    {
        _frames.Clear();
        LoadedProjectId = null;
        ActiveFrameIndex = -1;
        IsPlaying = false;
        Fps = 8;
        ZoomPercent = 100;
        ActiveTool = StudioTool.Pencil;
        ActiveAsciiGlyph = '@';
        PrimaryColor = "#E5A030";
        OnionSkinningEnabled = false;
        QuickPaintEnabled = false;
        HasUnsavedChanges = false;
        Metadata = new CanvasMetadata("Untitled Sprite", 64, 32, 8, CanvasMode.Ascii);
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

    public void ClearFrames()
    {
        _frames.Clear();
        ActiveFrameIndex = -1;
        IsPlaying = false;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void RegisterSaveHandler(Func<Task>? handler) => _saveHandler = handler;

    public Task RequestSaveAsync() => _saveHandler?.Invoke() ?? Task.CompletedTask;

    public void RegisterNewProjectHandler(Func<Task>? handler) => _newProjectHandler = handler;

    public Task RequestNewProjectAsync() => _newProjectHandler?.Invoke() ?? Task.CompletedTask;

    public void RegisterDeleteProjectHandler(Func<Task>? handler) => _deleteProjectHandler = handler;

    public Task RequestDeleteProjectAsync() => _deleteProjectHandler?.Invoke() ?? Task.CompletedTask;

    // -------------------------------------------------------------------------
    // Frame Management Actions
    // -------------------------------------------------------------------------

    public void AddFrame(ArtFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        var insertAt = ActiveFrameIndex >= 0 ? ActiveFrameIndex + 1 : _frames.Count;
        frame.Id = frame.Id == Guid.Empty ? Guid.NewGuid() : frame.Id;
        frame.DurationMs = Math.Max(40, 1000 / Fps);

        _frames.Insert(insertAt, frame);
        NormalizeOrderIndices();
        ActiveFrameIndex = insertAt;
        HasUnsavedChanges = true;

        NotifyStateChanged();
        OnFrameSelected?.Invoke(ActiveFrameIndex);
    }

    public void UpdateActiveFrameContent(string? asciiContent, string? pixelDataBase64)
    {
        if (ActiveFrame is not { } current)
        {
            return;
        }

        current.AsciiContent = asciiContent;
        current.PixelDataBase64 = pixelDataBase64;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void DuplicateFrame(int index)
    {
        if (index < 0 || index >= _frames.Count)
        {
            return;
        }

        var source = _frames[index];
        var copy = new ArtFrame
        {
            Id = Guid.NewGuid(),
            StudioProjectId = source.StudioProjectId,
            AsciiContent = source.AsciiContent,
            PixelDataBase64 = source.PixelDataBase64,
            DurationMs = source.DurationMs
        };

        _frames.Insert(index + 1, copy);
        NormalizeOrderIndices();
        ActiveFrameIndex = index + 1;
        HasUnsavedChanges = true;

        NotifyStateChanged();
        OnFrameSelected?.Invoke(ActiveFrameIndex);
    }

    public void DeleteFrame(int index)
    {
        if (index < 0 || index >= _frames.Count)
        {
            return;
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

    public void MoveFrameLeft(int index)
    {
        if (index <= 0 || index >= _frames.Count)
        {
            return;
        }

        (_frames[index - 1], _frames[index]) = (_frames[index], _frames[index - 1]);
        NormalizeOrderIndices();
        ActiveFrameIndex = index - 1;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void MoveFrameRight(int index)
    {
        if (index < 0 || index >= _frames.Count - 1)
        {
            return;
        }

        (_frames[index], _frames[index + 1]) = (_frames[index + 1], _frames[index]);
        NormalizeOrderIndices();
        ActiveFrameIndex = index + 1;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void ReplaceFrames(IEnumerable<ArtFrame> frames)
    {
        _frames.Clear();
        _frames.AddRange(frames);
        NormalizeOrderIndices();
        ActiveFrameIndex = _frames.Count > 0 ? 0 : -1;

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
        Metadata = Metadata with { Fps = Fps };

        var durationMs = Math.Max(40, 1000 / Fps);
        foreach (var frame in _frames)
        {
            frame.DurationMs = durationMs;
        }

        NotifyStateChanged();
    }

    public void SetPlaying(bool isPlaying)
    {
        IsPlaying = isPlaying && _frames.Count > 1;
        NotifyStateChanged();
    }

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
