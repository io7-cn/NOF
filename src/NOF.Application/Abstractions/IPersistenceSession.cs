namespace NOF.Application;

/// <summary>Coordinates staged business changes and integration messages in the current persistence scope.</summary>
public interface IPersistenceSession
{
    /// <summary>Flushes changes; an explicit surrounding transaction is committed separately.</summary>
    /// <exception cref="System.Data.DBConcurrencyException">A native optimistic-lock check failed; discard the scope before retrying.</exception>
    /// <exception cref="System.Data.DataException">The provider could not save data; the native cause is retained as InnerException.</exception>
    Task SaveChangesAsync(CancellationToken cancellationToken = default);

    /// <summary>Begins an explicit transaction shared by repositories and message staging in this session.</summary>
    Task<ITransaction> BeginTransactionAsync(CancellationToken cancellationToken = default);
}
