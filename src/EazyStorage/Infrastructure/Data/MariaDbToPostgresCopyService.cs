using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging;
using MySqlConnector;
using Npgsql;
using NpgsqlTypes;

namespace EazyStorage.Infrastructure.Data;

public static class MariaDbToPostgresCopyService
{
    public const string MarkerTableName = "__EazyStorageDataMigration";
    public const string DefaultMigrationKey = "MariaDbToPostgres_v1";
    private const long AdvisoryLockId = 8472910456123456789L;

    public sealed record MigrationResult(
        bool Executed,
        string Reason,
        long TotalRowsCopied,
        IReadOnlyDictionary<string, long> TableRowCounts);

    public static async Task<MigrationResult> RunIfNeededAsync(
        PostgresStorageDbContext pgDb,
        MariaDbMigrationOptions options,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(pgDb);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(logger);

        var pgConnectionString = pgDb.Database.GetConnectionString()
            ?? throw new InvalidOperationException("PostgreSQL connection string is not configured.");

        await using var pgConn = new NpgsqlConnection(pgConnectionString);
        await pgConn.OpenAsync(cancellationToken);

        await AcquireAdvisoryLockAsync(pgConn, cancellationToken);
        try
        {
            return await ExecuteUnderLockAsync(pgDb, pgConn, options, logger, cancellationToken);
        }
        finally
        {
            await ReleaseAdvisoryLockAsync(pgConn, CancellationToken.None);
        }
    }

    private static async Task<MigrationResult> ExecuteUnderLockAsync(
        PostgresStorageDbContext pgDb,
        NpgsqlConnection pgConn,
        MariaDbMigrationOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        await EnsureMarkerTableAsync(pgConn, cancellationToken);

        if (await HasCompletedMarkerAsync(pgConn, cancellationToken))
        {
            logger.LogInformation("MariaDB-to-PostgreSQL migration marker '{Key}' already exists; skipping CopyService.", DefaultMigrationKey);
            return new MigrationResult(false, "AlreadyMigrated", 0, new Dictionary<string, long>());
        }

        if (!options.Enabled)
        {
            return new MigrationResult(false, "Disabled", 0, new Dictionary<string, long>());
        }

        ValidateSourceOptions(options);
        var tables = DiscoverTables(pgDb.Model);
        await EnsureTargetTablesEmptyAsync(pgConn, tables, cancellationToken);

        return await CopyAllTablesAtomicallyAsync(pgConn, tables, options, logger, cancellationToken);
    }

    private static async Task<MigrationResult> CopyAllTablesAtomicallyAsync(
        NpgsqlConnection pgConn,
        IReadOnlyList<TableSchema> tables,
        MariaDbMigrationOptions options,
        ILogger logger,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var sourceConnStr = BuildSourceConnectionString(options);
        await using var mySqlConn = new MySqlConnection(sourceConnStr);
        await mySqlConn.OpenAsync(cancellationToken);

        var sourceTables = await LoadExistingSourceTablesAsync(mySqlConn, options.SourceName, cancellationToken);
        var tableCounts = new Dictionary<string, long>(StringComparer.Ordinal);
        long totalRows = 0;

        await using var tx = await pgConn.BeginTransactionAsync(cancellationToken);
        await ExecuteNonQueryAsync(pgConn, tx, "SET LOCAL session_replication_role = 'replica';", cancellationToken);

        foreach (var table in tables)
        {
            if (!sourceTables.TryGetValue(table.TableName, out var exactSourceTableName))
            {
                logger.LogWarning("Source MariaDB table '{Table}' not found; skipping.", table.TableName);
                tableCounts[table.TableName] = 0;
                continue;
            }

            var copied = await CopySingleTableAsync(mySqlConn, pgConn, exactSourceTableName, table, options.CommandTimeoutSeconds, cancellationToken);
            tableCounts[table.TableName] = copied;
            totalRows += copied;
            logger.LogInformation("Copied {Count} rows for table '{Table}'.", copied, table.TableName);
        }

        await ResetIdentitySequencesAsync(pgConn, tx, tables, cancellationToken);
        await VerifyRowCountsAsync(pgConn, tx, tableCounts, cancellationToken);
        await WriteCompletedMarkerAsync(pgConn, tx, options.SourceName, totalRows, tableCounts, cancellationToken);

        await tx.CommitAsync(cancellationToken);
        stopwatch.Stop();

        logger.LogInformation(
            "MariaDB-to-PostgreSQL CopyService completed: {TotalRows} rows across {TableCount} tables in {ElapsedMs} ms.",
            totalRows,
            tableCounts.Count,
            stopwatch.ElapsedMilliseconds);

        return new MigrationResult(true, "Completed", totalRows, tableCounts);
    }

    private static async Task<long> CopySingleTableAsync(
        MySqlConnection mySqlConn,
        NpgsqlConnection pgConn,
        string sourceTableName,
        TableSchema table,
        int commandTimeoutSeconds,
        CancellationToken cancellationToken)
    {
        var sourceCols = string.Join(", ", table.Columns.Select(c => $"`{c.ColumnName}`"));
        var targetCols = string.Join(", ", table.Columns.Select(c => $"\"{c.ColumnName}\""));

        await using var selectCmd = new MySqlCommand($"SELECT {sourceCols} FROM `{sourceTableName}`", mySqlConn)
        {
            CommandTimeout = commandTimeoutSeconds
        };
        await using var reader = await selectCmd.ExecuteReaderAsync(cancellationToken);

        await using var importer = await pgConn.BeginBinaryImportAsync(
            $"COPY \"{table.TableName}\" ({targetCols}) FROM STDIN (FORMAT BINARY)",
            cancellationToken);

        long count = 0;
        while (await reader.ReadAsync(cancellationToken))
        {
            await importer.StartRowAsync(cancellationToken);
            for (var i = 0; i < table.Columns.Count; i++)
            {
                await WriteColumnValueAsync(importer, reader, i, table.Columns[i], cancellationToken);
            }
            count++;
        }

        await importer.CompleteAsync(cancellationToken);
        return count;
    }

    private static Task WriteColumnValueAsync(
        NpgsqlBinaryImporter importer,
        MySqlDataReader reader,
        int ordinal,
        ColumnSchema col,
        CancellationToken cancellationToken)
    {
        if (reader.IsDBNull(ordinal))
            return importer.WriteNullAsync(cancellationToken);

        var raw = reader.GetValue(ordinal);
        var targetType = Nullable.GetUnderlyingType(col.ClrType) ?? col.ClrType;

        if (targetType == typeof(Guid))
            return importer.WriteAsync(ConvertToGuid(raw), NpgsqlDbType.Uuid, cancellationToken);
        if (targetType == typeof(bool))
            return importer.WriteAsync(Convert.ToBoolean(raw), NpgsqlDbType.Boolean, cancellationToken);
        if (targetType == typeof(DateTime))
            return importer.WriteAsync(DateTime.SpecifyKind(Convert.ToDateTime(raw), DateTimeKind.Utc), NpgsqlDbType.TimestampTz, cancellationToken);
        if (targetType == typeof(DateTimeOffset))
            return importer.WriteAsync(((DateTimeOffset)raw).ToUniversalTime(), NpgsqlDbType.TimestampTz, cancellationToken);
        if (targetType == typeof(int))
            return importer.WriteAsync(Convert.ToInt32(raw), NpgsqlDbType.Integer, cancellationToken);
        if (targetType == typeof(long))
            return importer.WriteAsync(Convert.ToInt64(raw), NpgsqlDbType.Bigint, cancellationToken);
        if (targetType == typeof(short) || targetType == typeof(byte))
            return importer.WriteAsync(Convert.ToInt16(raw), NpgsqlDbType.Smallint, cancellationToken);
        if (targetType == typeof(decimal))
            return importer.WriteAsync(Convert.ToDecimal(raw), NpgsqlDbType.Numeric, cancellationToken);
        if (targetType == typeof(double))
            return importer.WriteAsync(Convert.ToDouble(raw), NpgsqlDbType.Double, cancellationToken);
        if (targetType == typeof(float))
            return importer.WriteAsync(Convert.ToSingle(raw), NpgsqlDbType.Real, cancellationToken);
        if (targetType == typeof(byte[]))
            return importer.WriteAsync((byte[])raw, NpgsqlDbType.Bytea, cancellationToken);

        return importer.WriteAsync(raw.ToString() ?? string.Empty, NpgsqlDbType.Text, cancellationToken);
    }

    private static Guid ConvertToGuid(object raw) => raw switch
    {
        Guid g => g,
        string s => Guid.Parse(s),
        byte[] b => new Guid(b),
        _ => Guid.Parse(raw.ToString()!)
    };

    private static async Task EnsureTargetTablesEmptyAsync(
        NpgsqlConnection pgConn,
        IReadOnlyList<TableSchema> tables,
        CancellationToken cancellationToken)
    {
        foreach (var table in tables)
        {
            await using var cmd = new NpgsqlCommand($"SELECT EXISTS (SELECT 1 FROM \"{table.TableName}\" LIMIT 1);", pgConn);
            var hasRows = (bool)(await cmd.ExecuteScalarAsync(cancellationToken) ?? false);
            if (hasRows)
            {
                throw new InvalidOperationException(
                    $"PostgreSQL table '{table.TableName}' already contains data without migration marker '{DefaultMigrationKey}'. Aborting CopyService to prevent overwriting data.");
            }
        }
    }

    private static async Task ResetIdentitySequencesAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction tx,
        IReadOnlyList<TableSchema> tables,
        CancellationToken cancellationToken)
    {
        foreach (var table in tables)
        {
            foreach (var col in table.Columns.Where(c => c.IsIdentity))
            {
                var sql = $"""
                    SELECT setval(
                        pg_get_serial_sequence('"{table.TableName}"', '{col.ColumnName}'),
                        COALESCE((SELECT MAX("{col.ColumnName}") FROM "{table.TableName}"), 1),
                        EXISTS(SELECT 1 FROM "{table.TableName}")
                    );
                    """;
                await ExecuteNonQueryAsync(pgConn, tx, sql, cancellationToken);
            }
        }
    }

    private static async Task VerifyRowCountsAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction tx,
        IReadOnlyDictionary<string, long> expectedCounts,
        CancellationToken cancellationToken)
    {
        foreach (var (tableName, expected) in expectedCounts)
        {
            await using var cmd = new NpgsqlCommand($"SELECT COUNT(*) FROM \"{tableName}\";", pgConn, tx);
            var actual = Convert.ToInt64(await cmd.ExecuteScalarAsync(cancellationToken) ?? 0L);
            if (actual != expected)
            {
                throw new InvalidOperationException(
                    $"Row count verification failed for table '{tableName}': expected {expected}, found {actual} in PostgreSQL.");
            }
        }
    }

    private static async Task EnsureMarkerTableAsync(NpgsqlConnection pgConn, CancellationToken cancellationToken)
    {
        const string sql = $"""
            CREATE TABLE IF NOT EXISTS "{MarkerTableName}" (
                "MigrationKey" text PRIMARY KEY,
                "CompletedUtc" timestamp with time zone NOT NULL,
                "SourceDatabase" text NOT NULL,
                "TotalRowsCopied" bigint NOT NULL,
                "TableSummaryJson" text NOT NULL
            );
            """;
        await using var cmd = new NpgsqlCommand(sql, pgConn);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<bool> HasCompletedMarkerAsync(NpgsqlConnection pgConn, CancellationToken cancellationToken)
    {
        const string sql = $"SELECT EXISTS (SELECT 1 FROM \"{MarkerTableName}\" WHERE \"MigrationKey\" = @key);";
        await using var cmd = new NpgsqlCommand(sql, pgConn);
        cmd.Parameters.AddWithValue("key", DefaultMigrationKey);
        return (bool)(await cmd.ExecuteScalarAsync(cancellationToken) ?? false);
    }

    private static async Task WriteCompletedMarkerAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction tx,
        string sourceDatabase,
        long totalRows,
        IReadOnlyDictionary<string, long> tableCounts,
        CancellationToken cancellationToken)
    {
        const string sql = $"""
            INSERT INTO "{MarkerTableName}" ("MigrationKey", "CompletedUtc", "SourceDatabase", "TotalRowsCopied", "TableSummaryJson")
            VALUES (@key, @completedUtc, @sourceDb, @totalRows, @summary);
            """;
        await using var cmd = new NpgsqlCommand(sql, pgConn, tx);
        cmd.Parameters.AddWithValue("key", DefaultMigrationKey);
        cmd.Parameters.AddWithValue("completedUtc", DateTime.UtcNow);
        cmd.Parameters.AddWithValue("sourceDb", sourceDatabase);
        cmd.Parameters.AddWithValue("totalRows", totalRows);
        cmd.Parameters.AddWithValue("summary", JsonSerializer.Serialize(tableCounts));
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<Dictionary<string, string>> LoadExistingSourceTablesAsync(
        MySqlConnection mySqlConn,
        string databaseName,
        CancellationToken cancellationToken)
    {
        const string sql = "SELECT TABLE_NAME FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA = @schema AND TABLE_TYPE = 'BASE TABLE';";
        await using var cmd = new MySqlCommand(sql, mySqlConn);
        cmd.Parameters.AddWithValue("@schema", databaseName);

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var name = reader.GetString(0);
            result[name] = name;
        }
        return result;
    }

    private static IReadOnlyList<TableSchema> DiscoverTables(IModel model)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<TableSchema>();

        foreach (var entityType in model.GetEntityTypes())
        {
            var tableName = entityType.GetTableName();
            if (string.IsNullOrWhiteSpace(tableName) || !seen.Add(tableName))
                continue;

            var storeObject = StoreObjectIdentifier.Table(tableName, entityType.GetSchema());
            var columns = entityType.GetProperties()
                .Select(p =>
                {
                    var colName = p.GetColumnName(storeObject);
                    var converter = p.GetValueConverter();
                    var providerClrType = converter?.ProviderClrType ?? p.ClrType;
                    var isIdentity = p.ValueGenerated == ValueGenerated.OnAdd
                        && (providerClrType == typeof(int) || providerClrType == typeof(long));
                    return new ColumnSchema(colName!, providerClrType, isIdentity);
                })
                .Where(c => !string.IsNullOrWhiteSpace(c.ColumnName))
                .ToList();

            result.Add(new TableSchema(tableName, columns));
        }

        return result;
    }

    private static void ValidateSourceOptions(MariaDbMigrationOptions options)
    {
        if (string.IsNullOrWhiteSpace(options.SourceHost))
            throw new InvalidOperationException($"{MariaDbMigrationOptions.SectionName}:SourceHost is required when migration is enabled.");
        if (string.IsNullOrWhiteSpace(options.SourcePassword))
            throw new InvalidOperationException($"{MariaDbMigrationOptions.SectionName}:SourcePassword is required when migration is enabled.");
    }

    private static string BuildSourceConnectionString(MariaDbMigrationOptions options) =>
        new MySqlConnectionStringBuilder
        {
            Server = options.SourceHost,
            Port = options.SourcePort,
            Database = options.SourceName,
            UserID = options.SourceUser,
            Password = options.SourcePassword,
            DefaultCommandTimeout = (uint)Math.Max(30, options.CommandTimeoutSeconds)
        }.ConnectionString;

    private static async Task AcquireAdvisoryLockAsync(NpgsqlConnection pgConn, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_lock(@lockId);", pgConn);
        cmd.Parameters.AddWithValue("lockId", AdvisoryLockId);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ReleaseAdvisoryLockAsync(NpgsqlConnection pgConn, CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand("SELECT pg_advisory_unlock(@lockId);", pgConn);
        cmd.Parameters.AddWithValue("lockId", AdvisoryLockId);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task ExecuteNonQueryAsync(
        NpgsqlConnection pgConn,
        NpgsqlTransaction tx,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var cmd = new NpgsqlCommand(sql, pgConn, tx);
        await cmd.ExecuteNonQueryAsync(cancellationToken);
    }

    private sealed record TableSchema(string TableName, IReadOnlyList<ColumnSchema> Columns);
    private sealed record ColumnSchema(string ColumnName, Type ClrType, bool IsIdentity);
}
