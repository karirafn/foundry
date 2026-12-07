using System.Data.Common;

using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Foundry.Testing;

/// <summary>
/// Runs <paramref name="concurrentWrite"/> once, just before the context it is added to begins its first
/// transaction: after the code under test loaded its state and before its transition deletes it, which is
/// where another writer wins a race in production.
/// </summary>
public sealed class ConcurrentWriterInterceptor(Func<CancellationToken, Task> concurrentWrite) : DbTransactionInterceptor
{
    private bool _ran;

    public override async ValueTask<InterceptionResult<DbTransaction>> TransactionStartingAsync(
        DbConnection connection,
        TransactionStartingEventData eventData,
        InterceptionResult<DbTransaction> result,
        CancellationToken cancellationToken = default)
    {
        if (!_ran)
        {
            _ran = true;
            await concurrentWrite(cancellationToken);
        }

        return result;
    }
}
