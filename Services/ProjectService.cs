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
        Guid ownerId,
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
        if (ownerId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Sign in to save projects.");
        }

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
            OwnerId = ownerId,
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
        Guid? requesterId = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var project = await db.StudioProjects
            .AsNoTracking()
            .Include(p => p.ArtFrames.OrderBy(f => f.OrderIndex))
            .Include(p => p.Reactions)
            .FirstOrDefaultAsync(p => p.Id == projectId, ct);

        if (project is null)
        {
            return null;
        }

        if (!project.IsPublic && (!requesterId.HasValue || project.OwnerId != requesterId.Value))
        {
            throw new UnauthorizedAccessException("This project is private.");
        }

        return project;
    }

    public async Task SaveFramesAsync(
        Guid projectId,
        Guid requesterId,
        IEnumerable<ArtFrame> frames,
        CancellationToken ct = default)
    {
        if (requesterId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Sign in to update projects.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var project = await db.StudioProjects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct)
            ?? throw new KeyNotFoundException($"StudioProject '{projectId}' was not found.");

        if (project.OwnerId != requesterId)
        {
            throw new UnauthorizedAccessException("Only the project owner can update this project.");
        }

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
        Guid requesterId,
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
        if (requesterId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Sign in to update projects.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var project = await db.StudioProjects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct)
            ?? throw new KeyNotFoundException($"StudioProject '{projectId}' was not found.");

        if (project.OwnerId != requesterId)
        {
            throw new UnauthorizedAccessException("Only the project owner can update this project.");
        }

        project.Title = string.IsNullOrWhiteSpace(title) ? "Untitled Project" : title.Trim();
        project.AuthorName = string.IsNullOrWhiteSpace(authorName) ? project.AuthorName : authorName.Trim();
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

        var isPublic = await db.StudioProjects
            .AsNoTracking()
            .Where(p => p.Id == projectId)
            .Select(p => p.IsPublic)
            .FirstOrDefaultAsync(ct);

        if (!isPublic)
        {
            throw new UnauthorizedAccessException("Reactions are only enabled for public gallery projects.");
        }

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

    public async Task<IReadOnlyList<StudioProject>> GetMyProjectsAsync(
        Guid ownerId,
        int page = 1,
        int pageSize = 48,
        ProjectMode? mode = null,
        CancellationToken ct = default)
    {
        if (ownerId == Guid.Empty)
        {
            return [];
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var safePage = Math.Max(1, page);
        var safePageSize = Math.Clamp(pageSize, 1, 100);

        var query = db.StudioProjects
            .AsNoTracking()
            .Where(p => p.OwnerId == ownerId);

        if (mode.HasValue)
        {
            query = query.Where(p => p.Mode == mode.Value);
        }

        return await query
            .OrderByDescending(p => p.UpdatedAt)
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .Include(p => p.ArtFrames.OrderBy(f => f.OrderIndex))
            .Include(p => p.Reactions)
            .ToListAsync(ct);
    }

    public async Task<StudioProject> ForkProjectAsync(
        Guid sourceProjectId,
        Guid newOwnerId,
        string newAuthorName,
        string? newTitle = null,
        CancellationToken ct = default)
    {
        if (newOwnerId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Sign in to remix projects.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.StudioProjects
            .AsNoTracking()
            .Include(p => p.ArtFrames.OrderBy(f => f.OrderIndex))
            .FirstOrDefaultAsync(p => p.Id == sourceProjectId, ct)
            ?? throw new KeyNotFoundException($"Source project '{sourceProjectId}' was not found.");

        if (!source.IsPublic && source.OwnerId != newOwnerId)
        {
            throw new UnauthorizedAccessException("Cannot remix another user's private project.");
        }

        var now = DateTime.UtcNow;
        var forkedProjectId = Guid.NewGuid();

        var fork = new StudioProject
        {
            Id = forkedProjectId,
            OwnerId = newOwnerId,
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

    public async Task<bool> DeleteProjectAsync(
        Guid projectId,
        Guid requesterId,
        CancellationToken ct = default)
    {
        if (requesterId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Sign in to delete projects.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        var project = await db.StudioProjects
            .FirstOrDefaultAsync(p => p.Id == projectId, ct);
        if (project is null)
        {
            return false;
        }

        if (project.OwnerId != requesterId)
        {
            throw new UnauthorizedAccessException("Only the project owner can delete this project.");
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
