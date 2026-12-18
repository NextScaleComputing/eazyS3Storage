using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace EazyStorage.Service.Core.Services;

public static class GaleraRetryHelper
{
    private const int DefaultMaxAttempts = 5;

    public static async Task<T> ExecuteAsync<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                return await action();
            }
            catch (Exception ex) when (attempt < DefaultMaxAttempts && IsTransientConflict(ex))
            {
                var delayMs = Math.Min(400, (25 * (1 << (attempt - 1))) + Random.Shared.Next(5, 35));
                await Task.Delay(delayMs, cancellationToken);
            }
        }
    }

    public static Task ExecuteAsync(Func<Task> action, CancellationToken cancellationToken) =>
        ExecuteAsync(async () =>
        {
            await action();
            return true;
        }, cancellationToken);

    public static bool IsTransientConflict(Exception exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is DbUpdateConcurrencyException)
                return true;

            if (current is DbException dbEx)
            {
                var sqlState = dbEx.SqlState;
                if (sqlState is "40001" or "40P01")
                    return true;
                if (sqlState is "HY000" && IsDeadlockMessage(dbEx.Message))
                    return true;
                if (IsDeadlockMessage(dbEx.Message))
                    return true;
            }
        }

        return false;
    }

    private static bool IsDeadlockMessage(string? message) =>
        !string.IsNullOrWhiteSpace(message) && (
            message.Contains("Deadlock", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Lock wait timeout", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("WSREP detected deadlock", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("database is locked", StringComparison.OrdinalIgnoreCase));
}
