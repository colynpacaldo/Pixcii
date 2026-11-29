using Microsoft.EntityFrameworkCore;
using Pixcii.Data;
using Pixcii.Data.Models;

namespace Pixcii.Services;

public sealed class ProjectService(IDbContextFactory<AppDbContext> dbFactory)
{
    public async Task<IReadOnlyList<CustomPalette>> GetPalettesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.CustomPalettes
            .AsNoTracking()
            .OrderBy(p => p.Name)
            .ToListAsync(ct);
    }

    public async Task<StudioProject> CreateProjectAsync(
        string title,
        string authorName,
        ProjectMode mode = ProjectMode.PixelArt,
        int width = 32,
        int height = 32,
        int fps = 8,
        string paletteName = "PICO-8",
        string characterRamp = " .:-=+*#%@",
        bool isPublic = false,
        IEnumerable<ArtFrame>? initialFrames = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var now = DateTime.UtcNow;
        var clampedFps = Math.Clamp(fps, 1, 60);
        var projectId = Guid.NewGuid();

        var frames = initialFrames?
            .Select((frame, index) => new ArtFrame
            {
                Id = Guid.NewGuid(),
                StudioProjectId = projectId,
                OrderIndex = index,
                AsciiContent = frame.AsciiContent,
                PixelDataBase64 = frame.PixelDataBase64,
                DurationMs = frame.DurationMs > 0 ? frame.DurationMs : Math.Max(40, 1000 / clampedFps)
            })
            .ToList() ?? [];

        var project = new StudioProject
        {
            Id = projectId,
            Title = string.IsNullOrWhiteSpace(title) ? "Untitled Project" : title.Trim(),
            AuthorName = string.IsNullOrWhiteSpace(authorName) ? "Anonymous" : authorName.Trim(),
            Mode = mode,
            Width = width,
            Height = height,
            Fps = clampedFps,
            PaletteName = paletteName,
            CharacterRamp = characterRamp,
            IsPublic = isPublic,
            CreatedAt = now,
            UpdatedAt = now,
            ArtFrames = frames
        };

        db.StudioProjects.Add(project);
        await db.SaveChangesAsync(ct);
        return project;
    }

    public async Task<StudioProject?> GetProjectWithFramesAsync(
        Guid projectId,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        return await db.StudioProjects
            .AsNoTracking()
            .Include(p => p.ArtFrames.OrderBy(f => f.OrderIndex))
            .Include(p => p.Reactions)
            .FirstOrDefaultAsync(p => p.Id == projectId, ct);
    }

    public async Task SaveFramesAsync(
        Guid projectId,
        IEnumerable<ArtFrame> frames,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var project = await db.StudioProjects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct)
            ?? throw new KeyNotFoundException($"StudioProject '{projectId}' was not found.");

        await db.ArtFrames
            .Where(f => f.StudioProjectId == projectId)
            .ExecuteDeleteAsync(ct);

        var normalizedFrames = frames
            .Select((frame, index) => new ArtFrame
            {
                // Always issue fresh frame IDs on save so frames copied/reused across projects never collide on PK.
                Id = Guid.NewGuid(),
                StudioProjectId = projectId,
                OrderIndex = index,
                AsciiContent = frame.AsciiContent,
                PixelDataBase64 = frame.PixelDataBase64,
                DurationMs = frame.DurationMs > 0 ? frame.DurationMs : 120
            })
            .ToList();

        if (normalizedFrames.Count > 0)
        {
            db.ArtFrames.AddRange(normalizedFrames);
        }

        project.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
    }

    public async Task<StudioProject> UpdateProjectMetadataAsync(
        Guid projectId,
        string title,
        string authorName,
        ProjectMode mode,
        int width,
        int height,
        int fps,
        string paletteName,
        string characterRamp,
        bool isPublic,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var project = await db.StudioProjects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct)
            ?? throw new KeyNotFoundException($"StudioProject '{projectId}' was not found.");

        project.Title = string.IsNullOrWhiteSpace(title) ? "Untitled Project" : title.Trim();
        project.AuthorName = string.IsNullOrWhiteSpace(authorName) ? "Anonymous" : authorName.Trim();
        project.Mode = mode;
        project.Width = width;
        project.Height = height;
        project.Fps = Math.Clamp(fps, 1, 60);
        project.PaletteName = paletteName;
        project.CharacterRamp = characterRamp;
        project.IsPublic = isPublic;
        project.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        return project;
    }

    public async Task<Dictionary<string, int>> AddReactionAsync(
        Guid projectId,
        string reactionType,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var normalized = string.IsNullOrWhiteSpace(reactionType) ? "Art" : reactionType.Trim();
        db.ProjectReactions.Add(new ProjectReaction
        {
            Id = Guid.NewGuid(),
            StudioProjectId = projectId,
            ReactionType = normalized,
            CreatedAt = DateTime.UtcNow
        });

        await db.SaveChangesAsync(ct);

        return await db.ProjectReactions
            .AsNoTracking()
            .Where(r => r.StudioProjectId == projectId)
            .GroupBy(r => r.ReactionType)
            .Select(g => new { Type = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Type, x => x.Count, ct);
    }

    public async Task<IReadOnlyList<StudioProject>> GetPublicGalleryAsync(
        int page = 1,
        int pageSize = 24,
        ProjectMode? mode = null,
        bool mostPopular = false,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.StudioProjects
            .AsNoTracking()
            .Where(p => p.IsPublic);

        if (mode.HasValue)
        {
            query = query.Where(p => p.Mode == mode.Value);
        }

        IOrderedQueryable<StudioProject> ordered = mostPopular
            ? query.OrderByDescending(p => p.Reactions.Count).ThenByDescending(p => p.UpdatedAt)
            : query.OrderByDescending(p => p.UpdatedAt);

        return await ordered
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .Include(p => p.ArtFrames.OrderBy(f => f.OrderIndex))
            .Include(p => p.Reactions)
            .ToListAsync(ct);
    }

    public async Task<StudioProject> ForkProjectAsync(
        Guid sourceProjectId,
        string newAuthorName,
        string? newTitle = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.StudioProjects
            .AsNoTracking()
            .Include(p => p.ArtFrames.OrderBy(f => f.OrderIndex))
            .FirstOrDefaultAsync(p => p.Id == sourceProjectId, ct)
            ?? throw new KeyNotFoundException($"Source project '{sourceProjectId}' was not found.");

        var now = DateTime.UtcNow;
        var forkedProjectId = Guid.NewGuid();

        var fork = new StudioProject
        {
            Id = forkedProjectId,
            Title = string.IsNullOrWhiteSpace(newTitle) ? $"{source.Title} (Remix)" : newTitle.Trim(),
            AuthorName = string.IsNullOrWhiteSpace(newAuthorName) ? "Anonymous" : newAuthorName.Trim(),
            Mode = source.Mode,
            Width = source.Width,
            Height = source.Height,
            Fps = source.Fps,
            PaletteName = source.PaletteName,
            CharacterRamp = source.CharacterRamp,
            IsPublic = false,
            RemixedFromId = source.Id,
            CreatedAt = now,
            UpdatedAt = now,
            ArtFrames = source.ArtFrames
                .OrderBy(f => f.OrderIndex)
                .Select((f, idx) => new ArtFrame
                {
                    Id = Guid.NewGuid(),
                    StudioProjectId = forkedProjectId,
                    OrderIndex = idx,
                    AsciiContent = f.AsciiContent,
                    PixelDataBase64 = f.PixelDataBase64,
                    DurationMs = f.DurationMs
                })
                .ToList()
        };

        db.StudioProjects.Add(fork);
        await db.SaveChangesAsync(ct);
        return fork;
    }

    public async Task<bool> DeleteProjectAsync(Guid projectId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var project = await db.StudioProjects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null)
        {
            return false;
        }

        // Preserve any remixed child projects by clearing their RemixedFromId reference first.
        await db.StudioProjects
            .Where(p => p.RemixedFromId == projectId)
            .ExecuteUpdateAsync(s => s.SetProperty(p => p.RemixedFromId, (Guid?)null), ct);

        db.StudioProjects.Remove(project);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }
}
