using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public sealed record StudioUndoSnapshot(
    ProjectMode Mode,
    AsciiResult? Ascii,
    PixelArtResult? Pixel,
    IReadOnlyList<ArtFrame> Frames,
    int ActiveFrameIndex,
    int Fps
);

/// <summary>
/// Unified undo/redo history covering both canvas edits and timeline frame operations.
/// </summary>
public sealed class UndoService
{
    public const int MaxHistoryDepth = 100;

    private readonly List<StudioUndoSnapshot> _undoStack = [];
    private readonly List<StudioUndoSnapshot> _redoStack = [];

    public event Action? OnChange;

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public int UndoCount => _undoStack.Count;
    public int RedoCount => _redoStack.Count;

    public void PushSnapshot(StudioUndoSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        _undoStack.Add(CloneSnapshot(snapshot));
        if (_undoStack.Count > MaxHistoryDepth)
        {
            _undoStack.RemoveAt(0);
        }

        _redoStack.Clear();
        OnChange?.Invoke();
    }

    public bool TryUndo(StudioUndoSnapshot currentState, out StudioUndoSnapshot? restored)
    {
        if (_undoStack.Count == 0)
        {
            restored = null;
            return false;
        }

        var target = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);

        _redoStack.Add(CloneSnapshot(currentState));
        if (_redoStack.Count > MaxHistoryDepth)
        {
            _redoStack.RemoveAt(0);
        }

        restored = CloneSnapshot(target);
        OnChange?.Invoke();
        return true;
    }

    public bool TryRedo(StudioUndoSnapshot currentState, out StudioUndoSnapshot? restored)
    {
        if (_redoStack.Count == 0)
        {
            restored = null;
            return false;
        }

        var target = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);

        _undoStack.Add(CloneSnapshot(currentState));
        if (_undoStack.Count > MaxHistoryDepth)
        {
            _undoStack.RemoveAt(0);
        }

        restored = CloneSnapshot(target);
        OnChange?.Invoke();
        return true;
    }

    public void Clear()
    {
        if (_undoStack.Count == 0 && _redoStack.Count == 0)
        {
            return;
        }

        _undoStack.Clear();
        _redoStack.Clear();
        OnChange?.Invoke();
    }

    public static StudioUndoSnapshot CloneSnapshot(StudioUndoSnapshot snapshot)
    {
        var asciiCopy = snapshot.Ascii is null
            ? null
            : snapshot.Ascii with { Grid = (AsciiCell[,])snapshot.Ascii.Grid.Clone() };

        var pixelCopy = snapshot.Pixel is null
            ? null
            : snapshot.Pixel with { HexGrid = (string[,])snapshot.Pixel.HexGrid.Clone() };

        var framesCopy = snapshot.Frames
            .Select(f => new ArtFrame
            {
                Id = f.Id,
                StudioProjectId = f.StudioProjectId,
                OrderIndex = f.OrderIndex,
                AsciiContent = f.AsciiContent,
                PixelDataBase64 = null,
                DurationMs = f.DurationMs
            })
            .ToList();

        return new StudioUndoSnapshot(
            snapshot.Mode,
            asciiCopy,
            pixelCopy,
            framesCopy,
            snapshot.ActiveFrameIndex,
            snapshot.Fps);
    }
}
