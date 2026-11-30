using System.ComponentModel.DataAnnotations;

namespace Pixcii.Data.Models;

public class UserAccount
{
    [Key]
    public Guid Id { get; set; } = Guid.NewGuid();

    [Required]
    [MaxLength(40)]
    public string Username { get; set; } = string.Empty;

    [Required]
    [MaxLength(40)]
    public string NormalizedUsername { get; set; } = string.Empty;

    [Required]
    [MaxLength(80)]
    public string DisplayName { get; set; } = string.Empty;

    [MaxLength(254)]
    public string Email { get; set; } = string.Empty;

    [MaxLength(254)]
    public string NormalizedEmail { get; set; } = string.Empty;

    [MaxLength(240)]
    public string Bio { get; set; } = string.Empty;

    public string? AvatarDataUrl { get; set; }

    [Required]
    [MaxLength(512)]
    public string PasswordHash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<StudioProject> Projects { get; set; } = [];
}
