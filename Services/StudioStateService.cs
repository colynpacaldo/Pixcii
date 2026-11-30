using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public enum CanvasEdge
{
    Top,
    Bottom,
    Left,
    Right
}

public sealed class StudioStateService(UndoService undoService)
{
    public event Action? OnChange;
    public event Action? OnStateRestored;
    public event Action? OnDownloadRequested;

    private Func<Task>? _saveHandler;
    private Func<Task>? _newProjectHandler;
    private Func<Task>? _deleteProjectHandler;

    public Guid? LoadedProjectId { get; private set; }
    public Guid? LoadedProjectOwnerId { get; private set; }
    public bool TouchUpEnabled { get; private set; }
    public StudioTool ActiveTool { get; private set; } = StudioTool.Pencil;
    public string ProjectName { get; private set; } = "Untitled project";
    public IReadOnlyList<string> RecentColors { get; private set; } = [];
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
    /// Incremented when C# updates canvas pixel/glyph data from outside the JS canvas editor.
    /// </summary>
    public long CanvasRevision { get; private set; }

    public ProjectMode CurrentProjectMode { get; private set; } = ProjectMode.Ascii;
    public AsciiResult? CurrentAscii { get; private set; }
    public PixelArtResult? CurrentPixel { get; private set; }

    public void SelectTool(StudioTool tool)
    {
        ActiveTool = tool;
        NotifyStateChanged();
    }

    public void SetProjectName(string title)
    {
        var normalized = string.IsNullOrWhiteSpace(title) ? "Untitled project" : title.Trim();
        if (string.Equals(ProjectName, normalized, StringComparison.Ordinal))
        {
            return;
        }

        ProjectName = normalized;
        HasUnsavedChanges = true;
        NotifyStateChanged();
    }

    public void RequestDownload() => OnDownloadRequested?.Invoke();

    public void SetTouchUpEnabled(bool enabled)
    {
        if (TouchUpEnabled != enabled)
        {
            TouchUpEnabled = enabled;
            NotifyStateChanged();
        }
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
        RecentColors = [hex, .. RecentColors.Where(color => !string.Equals(color, hex, StringComparison.OrdinalIgnoreCase)).Take(7)];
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
        CurrentProjectMode = mode;
        NotifyStateChanged();
    }

    public void ResetForNewProject()
    {
        undoService.Clear();
        LoadedProjectId = null;
        LoadedProjectOwnerId = null;
        ZoomPercent = 100;
        ActiveTool = StudioTool.Pencil;
        ActiveAsciiGlyph = '@';
        PrimaryColor = "#E5A030";
        TouchUpEnabled = false;
        HasUnsavedChanges = false;
        CurrentProjectMode = ProjectMode.Ascii;
        CurrentAscii = null;
        CurrentPixel = null;
        ProjectName = "Untitled project";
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

            CurrentPixel = new PixelArtResult(cols, rows, cols, rows, string.Empty, hexGrid);
            CurrentProjectMode = ProjectMode.PixelArt;
            CanvasWidth = cols;
            CanvasHeight = rows;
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

            CurrentPixel = new PixelArtResult(CurrentPixel.Width, CurrentPixel.Height, CurrentPixel.Width, CurrentPixel.Height, string.Empty, cleared);
            HasUnsavedChanges = true;
            CanvasRevision++;
            NotifyStateChanged();
        }
    }

    public bool ResizeActiveCanvasEdge(CanvasEdge edge, int delta, AsciiColorMode asciiColorMode)
    {
        if (delta == 0)
        {
            return false;
        }

        var step = delta > 0 ? 1 : -1;
        var isVertical = edge is CanvasEdge.Top or CanvasEdge.Bottom;

        if (CurrentProjectMode == ProjectMode.Ascii && CurrentAscii is { } ascii)
        {
            var oldRows = ascii.Rows;
            var oldCols = ascii.Columns;
            var newRows = isVertical ? oldRows + step : oldRows;
            var newCols = isVertical ? oldCols : oldCols + step;

            if (newRows < 1 || newCols < 1 || newRows > 512 || newCols > 512)
            {
                return false;
            }

            CaptureUndoSnapshot();

            var isLightBg = ascii.LightBackground;
            var defaultHex = isLightBg ? "#181818" : "#EAE6DF";
            var nextGrid = new AsciiCell[newRows, newCols];
            var rowOffset = edge == CanvasEdge.Top ? step : 0;
            var colOffset = edge == CanvasEdge.Left ? step : 0;

            for (var r = 0; r < newRows; r++)
            {
                var srcRow = r - rowOffset;
                for (var c = 0; c < newCols; c++)
                {
                    var srcCol = c - colOffset;
                    nextGrid[r, c] = srcRow >= 0 && srcRow < oldRows && srcCol >= 0 && srcCol < oldCols
                        ? ascii.Grid[srcRow, srcCol]
                        : new AsciiCell(' ', defaultHex);
                }
            }

            var (plain, html) = MediaConversionService.BuildAsciiTextAndHtml(nextGrid, asciiColorMode, isLightBg);
            CurrentAscii = new AsciiResult(newCols, newRows, plain, html, nextGrid, isLightBg);
            CanvasWidth = newCols;
            CanvasHeight = newRows;
            HasUnsavedChanges = true;
            CanvasRevision++;
            NotifyStateChanged();
            return true;
        }

        if (CurrentProjectMode == ProjectMode.PixelArt && CurrentPixel is { } pixel)
        {
            var oldRows = pixel.Height;
            var oldCols = pixel.Width;
            var newRows = isVertical ? oldRows + step : oldRows;
            var newCols = isVertical ? oldCols : oldCols + step;

            if (newRows < 1 || newCols < 1 || newRows > 512 || newCols > 512)
            {
                return false;
            }

            CaptureUndoSnapshot();

            var nextGrid = new string[newRows, newCols];
            var rowOffset = edge == CanvasEdge.Top ? step : 0;
            var colOffset = edge == CanvasEdge.Left ? step : 0;

            for (var r = 0; r < newRows; r++)
            {
                var srcRow = r - rowOffset;
                for (var c = 0; c < newCols; c++)
                {
                    var srcCol = c - colOffset;
                    nextGrid[r, c] = srcRow >= 0 && srcRow < oldRows && srcCol >= 0 && srcCol < oldCols
                        ? pixel.HexGrid[srcRow, srcCol]
                        : string.Empty;
                }
            }

            CurrentPixel = new PixelArtResult(newCols, newRows, newCols, newRows, string.Empty, nextGrid);
            CanvasWidth = newCols;
            CanvasHeight = newRows;
            HasUnsavedChanges = true;
            CanvasRevision++;
            NotifyStateChanged();
            return true;
        }

        return false;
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
        CurrentPixel);

    private void RestoreUndoSnapshot(StudioUndoSnapshot snapshot)
    {
        CurrentProjectMode = snapshot.Mode;
        CurrentAscii = snapshot.Ascii;
        CurrentPixel = snapshot.Pixel;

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

    private void NotifyStateChanged() => OnChange?.Invoke();
}
