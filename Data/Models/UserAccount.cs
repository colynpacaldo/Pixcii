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

    [Required]
    [MaxLength(512)]
    public string PasswordHash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public ICollection<StudioProject> Projects { get; set; } = [];
}
