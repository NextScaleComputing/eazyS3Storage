using System.Xml.Linq;
using EazyStorage.Infrastructure.Data;
using EazyStorage.Infrastructure.Entities;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Cluster;

public sealed class DatabaseXmlRepository(
    IServiceScopeFactory scopeFactory,
    ILogger<DatabaseXmlRepository> logger) : IXmlRepository
{
    public IReadOnlyCollection<XElement> GetAllElements()
    {
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var records = db.DataProtectionKeys.AsNoTracking()
            .OrderBy(x => x.CreatedUtc)
            .ToList();

        var elements = new List<XElement>(records.Count);
        foreach (var record in records)
        {
            try
            {
                elements.Add(XElement.Parse(record.Xml));
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Skipping malformed DataProtection key '{FriendlyName}'.", record.FriendlyName);
            }
        }

        return elements;
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        ArgumentNullException.ThrowIfNull(element);
        var keyName = string.IsNullOrWhiteSpace(friendlyName)
            ? $"key-{Guid.NewGuid():N}"
            : friendlyName.Trim();
        var xml = element.ToString(SaveOptions.DisableFormatting);

        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<StorageDbContext>();
        var existing = db.DataProtectionKeys.SingleOrDefault(x => x.FriendlyName == keyName);
        if (existing is null)
        {
            db.DataProtectionKeys.Add(new DataProtectionKeyRecord
            {
                Id = Guid.NewGuid(),
                FriendlyName = keyName,
                Xml = xml,
                CreatedUtc = DateTime.UtcNow
            });
        }
        else
        {
            existing.Xml = xml;
        }

        db.SaveChanges();
    }
}

public static class DataProtectionKeyMigrator
{
    public static async Task<int> ImportLegacyFileKeysAsync(
        StorageDbContext db,
        string legacyDirectoryPath,
        ILogger? logger = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(legacyDirectoryPath)) return 0;

        var files = Directory.GetFiles(legacyDirectoryPath, "key-*.xml");
        if (files.Length == 0) return 0;

        var existingNames = (await db.DataProtectionKeys.AsNoTracking()
            .Select(x => x.FriendlyName)
            .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var imported = 0;
        foreach (var filePath in files.OrderBy(x => x, StringComparer.Ordinal))
        {
            var friendlyName = Path.GetFileNameWithoutExtension(filePath);
            if (existingNames.Contains(friendlyName)) continue;

            var content = await File.ReadAllTextAsync(filePath, cancellationToken);
            var parsed = XElement.Parse(content);
            db.DataProtectionKeys.Add(new DataProtectionKeyRecord
            {
                Id = Guid.NewGuid(),
                FriendlyName = friendlyName,
                Xml = parsed.ToString(SaveOptions.DisableFormatting),
                CreatedUtc = File.GetCreationTimeUtc(filePath)
            });
            existingNames.Add(friendlyName);
            imported++;
        }

        if (imported > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            logger?.LogInformation("Imported {Count} legacy DataProtection XML key(s) from {Directory} into MariaDB.", imported, legacyDirectoryPath);
        }

        return imported;
    }
}
