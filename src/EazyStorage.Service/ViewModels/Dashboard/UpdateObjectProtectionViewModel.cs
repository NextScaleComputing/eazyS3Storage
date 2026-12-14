using System.ComponentModel.DataAnnotations;

namespace EazyStorage.Service.ViewModels.Dashboard;

public sealed class UpdateObjectProtectionViewModel
{
    [Required]
    public bool? IsProtected { get; set; }
    [Required]
    [StringLength(512, MinimumLength = 1)]
    public string Reason { get; set; } = string.Empty;
}
