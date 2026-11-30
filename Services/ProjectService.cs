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

    public async Task<CustomPalette> CreatePaletteAsync(
        string name,
        IReadOnlyList<string> hexColors,
        string createdBy,
        CancellationToken ct = default)
    {
        var trimmedName = name?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedName) || trimmedName.Length > 80)
        {
            throw new ArgumentException("Palette name must be between 1 and 80 characters.", nameof(name));
        }

        var normalizedColors = hexColors
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Select(c => MediaConversionService.FormatHexColor(MediaConversionService.ParseHexColor(c)))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(64)
            .ToArray();

        if (normalizedColors.Length < 2)
        {
            throw new ArgumentException("At least 2 valid hex colors are required.", nameof(hexColors));
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var duplicate = await db.CustomPalettes
            .AnyAsync(p => p.Name.ToLower() == trimmedName.ToLower(), ct);
        if (duplicate)
        {
            throw new InvalidOperationException($"A palette named \"{trimmedName}\" already exists.");
        }

        var palette = new CustomPalette
        {
            Id = Guid.NewGuid(),
            Name = trimmedName,
            CreatedBy = string.IsNullOrWhiteSpace(createdBy) ? "User" : createdBy.Trim(),
            HexColors = normalizedColors
        };

        db.CustomPalettes.Add(palette);
        await db.SaveChangesAsync(ct);
        return palette;
    }

    public async Task<bool> DeletePaletteAsync(
        Guid paletteId,
        string requesterDisplayName,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var palette = await db.CustomPalettes.FirstOrDefaultAsync(p => p.Id == paletteId, ct);
        if (palette is null)
        {
            return false;
        }

        if (string.Equals(palette.CreatedBy, "Pixcii Built-in", StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Built-in palettes cannot be deleted.");
        }

        if (!string.Equals(palette.CreatedBy, requesterDisplayName?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new UnauthorizedAccessException("Only the palette creator can delete this palette.");
        }

        db.CustomPalettes.Remove(palette);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<StudioProject> CreateProjectAsync(
        Guid ownerId,
        string title,
        string authorName,
        ProjectMode mode = ProjectMode.PixelArt,
        int width = 32,
        int height = 32,
        string paletteName = "PICO-8",
        string characterRamp = " .:-=+*#%@",
        bool isPublic = false,
        string? asciiContent = null,
        string? pixelDataBase64 = null,
        CancellationToken ct = default)
    {
        if (ownerId == Guid.Empty)
        {
            throw new UnauthorizedAccessException("Sign in to save projects.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var now = DateTime.UtcNow;

        var project = new StudioProject
        {
            OwnerId = ownerId,
            Title = string.IsNullOrWhiteSpace(title) ? "Untitled Project" : title.Trim(),
            AuthorName = string.IsNullOrWhiteSpace(authorName) ? "Anonymous" : authorName.Trim(),
            Mode = mode,
            Width = width,
            Height = height,
            PaletteName = paletteName,
            CharacterRamp = characterRamp,
            IsPublic = isPublic,
            CreatedAt = now,
            UpdatedAt = now,
            AsciiContent = asciiContent,
            PixelDataBase64 = pixelDataBase64
        };

        db.StudioProjects.Add(project);
        await db.SaveChangesAsync(ct);
        return project;
    }

    public async Task<StudioProject?> GetProjectAsync(
        Guid projectId,
        Guid? requesterId = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var project = await db.StudioProjects
            .AsNoTracking()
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

    public async Task<StudioProject> UpdateProjectMetadataAsync(
        Guid projectId,
        Guid requesterId,
        string title,
        string authorName,
        ProjectMode mode,
        int width,
        int height,
        string paletteName,
        string characterRamp,
        bool isPublic,
        string? asciiContent,
        string? pixelDataBase64,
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
        project.PaletteName = paletteName;
        project.CharacterRamp = characterRamp;
        project.IsPublic = isPublic;
        project.AsciiContent = asciiContent;
        project.PixelDataBase64 = pixelDataBase64;
        project.UpdatedAt = DateTime.UtcNow;

        await db.SaveChangesAsync(ct);
        return project;
    }

    public async Task<IReadOnlyList<StudioProject>> GetPublicGalleryAsync(
        int page = 1,
        int pageSize = 24,
        ProjectMode? mode = null,
        bool mostRemixed = false,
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

        var orderedQuery = mostRemixed
            ? query.OrderByDescending(p => db.StudioProjects.Count(remix => remix.RemixedFromId == p.Id))
                .ThenByDescending(p => p.UpdatedAt)
            : query.OrderByDescending(p => p.UpdatedAt);

        return await orderedQuery
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .Include(p => p.Owner)
            .Include(p => p.RemixedFrom)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<StudioProject>> GetPublicProjectsByOwnerAsync(
        Guid ownerId,
        CancellationToken ct = default)
    {
        if (ownerId == Guid.Empty)
        {
            return [];
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.StudioProjects
            .AsNoTracking()
            .Where(p => p.IsPublic && p.OwnerId == ownerId)
            .OrderByDescending(p => p.UpdatedAt)
            .Include(p => p.Owner)
            .Include(p => p.RemixedFrom)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<StudioProject>> GetPublicProjectsByAuthorNameAsync(
        string authorName,
        CancellationToken ct = default)
    {
        var trimmed = authorName?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(trimmed))
        {
            return [];
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.StudioProjects
            .AsNoTracking()
            .Where(p => p.IsPublic && p.AuthorName.ToLower() == trimmed.ToLower())
            .OrderByDescending(p => p.UpdatedAt)
            .Include(p => p.Owner)
            .Include(p => p.RemixedFrom)
            .ToListAsync(ct);
    }

    public async Task<IReadOnlyList<StudioProject>> GetMyProjectsAsync(
        Guid ownerId,
        int page = 1,
        int pageSize = 48,
        ProjectMode? mode = null,
        bool mostRemixed = false,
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

        var orderedQuery = mostRemixed
            ? query.OrderByDescending(p => db.StudioProjects.Count(remix => remix.RemixedFromId == p.Id))
                .ThenByDescending(p => p.UpdatedAt)
            : query.OrderByDescending(p => p.UpdatedAt);

        return await orderedQuery
            .Skip((safePage - 1) * safePageSize)
            .Take(safePageSize)
            .Include(p => p.Owner)
            .Include(p => p.RemixedFrom)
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
            throw new UnauthorizedAccessException("Sign in to edit a copy.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.StudioProjects
            .AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == sourceProjectId, ct)
            ?? throw new KeyNotFoundException($"Source project '{sourceProjectId}' was not found.");

        if (!source.IsPublic && source.OwnerId != newOwnerId)
        {
            throw new UnauthorizedAccessException("You can't edit a copy of another user's private project.");
        }

        var now = DateTime.UtcNow;
        var fork = new StudioProject
        {
            OwnerId = newOwnerId,
            Title = string.IsNullOrWhiteSpace(newTitle) ? $"{source.Title} (Copy)" : newTitle.Trim(),
            AuthorName = string.IsNullOrWhiteSpace(newAuthorName) ? "Anonymous" : newAuthorName.Trim(),
            Mode = source.Mode,
            Width = source.Width,
            Height = source.Height,
            PaletteName = source.PaletteName,
            CharacterRamp = source.CharacterRamp,
            IsPublic = false,
            RemixedFromId = source.Id,
            CreatedAt = now,
            UpdatedAt = now,
            AsciiContent = source.AsciiContent,
            PixelDataBase64 = source.PixelDataBase64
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
