using EazyStorage.Infrastructure.Entities;

namespace EazyStorage.Service.Authentication;

public static class RoleNames
{
    public const string Admin = "Admin";
    public const string Operator = "Operator";
    public const string Viewer = "Viewer";

    public const string AdminOrOperator = $"{Admin},{Operator}";
    public const string AnyRole = $"{Admin},{Operator},{Viewer}";

    public static string ToRoleName(UserRole role) => role switch
    {
        UserRole.Admin => Admin,
        UserRole.Operator => Operator,
        UserRole.Viewer => Viewer,
        _ => Viewer
    };

    public static bool TryParse(string? value, out UserRole role)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            role = default;
            return false;
        }

        return Enum.TryParse(value.Trim(), ignoreCase: true, out role) && Enum.IsDefined(role);
    }
}
