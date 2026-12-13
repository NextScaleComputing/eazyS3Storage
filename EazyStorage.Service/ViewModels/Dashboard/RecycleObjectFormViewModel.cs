namespace EazyStorage.Service.ViewModels.Dashboard;

public sealed record RecycleObjectFormViewModel(Guid BucketId, Guid ObjectId, bool IsProtected, string? ReturnUrl = null);
