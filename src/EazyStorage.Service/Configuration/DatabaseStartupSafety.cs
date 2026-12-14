namespace EazyStorage.Service.Configuration;

public static class DatabaseStartupSafety
{
    public static void Validate(IHostEnvironment environment, IConfiguration configuration)
    {
        if (environment.IsProduction() && configuration.GetValue<bool>("Database:ResetOnStartup"))
            throw new InvalidOperationException("Database:ResetOnStartup is prohibited in Production. Disable it before starting the service.");
    }
}
