namespace EazyStorage.Infrastructure.Data;

public sealed class MariaDbMigrationOptions
{
    public const string SectionName = "Database:Migration";

    public bool Enabled { get; set; }
    public string SourceHost { get; set; } = string.Empty;
    public uint SourcePort { get; set; } = 3306;
    public string SourceName { get; set; } = "eazystorage";
    public string SourceUser { get; set; } = "root";
    public string SourcePassword { get; set; } = string.Empty;
    public int BatchSize { get; set; } = 2000;
    public int CommandTimeoutSeconds { get; set; } = 300;
}
