# Aggregate repositories and native persistence

[简体中文](../../zh-CN/design/persistence-boundaries.md) · [Development](../README.md)

Domain owns aggregate-specific repository interfaces. Application owns DTO read ports and the
provider-neutral IPersistenceSession. A business write store may compose its aggregate repository
and the session. Hosts implement business ports using their chosen native persistence APIs.

```csharp
public interface IConfigNodeRepository
{
    Task<ConfigNode?> GetAsync(ConfigNodeId id, CancellationToken ct = default);
    void Add(ConfigNode node);
    void Remove(ConfigNode node);
}

// Application write port
public interface IConfigNodeStore : IConfigNodeRepository, IPersistenceSession
{
}
```

The sample write handlers inject IConfigNodeStore and save once after staging changes. The adapter
uses the scoped DbContext for native queries and delegates saving and transaction creation to the
provider's IPersistenceSession. The host registers the adapter under its business ports and keeps
IPersistenceSession registered to the provider. With `[AutoInject]`, use `RegisterTypes` to list the
business ports explicitly and omit the inherited IPersistenceSession. DTO reads and hierarchy
staging have their own ports.
A precheck never replaces a database uniqueness or concurrency constraint.

## Shared persistence session

IPersistenceSession.SaveChangesAsync returns Task without provider-dependent counts.
BeginTransactionAsync returns ITransaction with async commit, rollback and disposal. Saving flushes
inside an explicit transaction, and committing makes those changes durable. Dispose or roll back an
incomplete transaction and discard the scope before retrying. Recover idempotently if the commit
outcome is unknown.

Saving through a business store flushes all changes staged in its session, including changes from
other ports and the Outbox when they share that session. Handlers spanning multiple write ports or
staging only Outbox messages can inject IPersistenceSession directly and save once.

Native persistence retains IOutboxStore and the shared application persistence session. There is no Inbox store, claim, receipt or consumer model. Message endpoints require no database; business handlers/filters choose saves, transactions and atomic idempotency constraints. Native EF/NHibernate Outbox operations preserve bounded claims, tenant isolation, delays, lease recovery and owner fencing. Resolve old Inbox work and review the guarded table-removal migration before deployment; see [Outbox and migration](transactional-outbox.md).

## Native provider implementations

The application IPersistenceSession exposes saving and explicit transactions. Providers use native
query, update and model APIs for the rest of their persistence work. The former cross-ORM session
factory, entity sets, query and model APIs, and reflection-based memory ORM were removed.

EF-specific model extensions implement IEFCoreModelConfiguration.Configure(ModelBuilder) in the
EF provider package, using native EF APIs. NHibernate extensions register Action<ModelMapper>
callbacks and configure native mapping-by-code. Value-object conversion and EF length/collection,
tenant and soft-delete conventions remain provider features. Application code injects neither model
configuration nor native sessions.

## Identity persistence

The OIDC protocol and store integration packages are removed. Hosts use upstream providers directly. The Sample consumes Keycloak through native authentication handlers; identity data is owned by the provider. Its EF model no longer contains OpenIddict entities, and the model-only transition preserves historical physical identity tables for a reviewed retention decision. See [host composition and identity migration](host-composition.md).

## Memory messages and tests

AddOutbox selects the development memory Outbox backend if no native/custom store was chosen. AddInMemoryMessagingPersistence registers
its host-local, tenant-partitioned state and scoped message persistence session; AddOutbox selects
its stores unless a native provider or custom store is configured. Capabilities and workers remain
opt-in. Native and custom registrations work before or after capability assembly.

This backend stores only outgoing intents. It atomically commits staged messages, isolates tenants and fences Outbox claims. It has no arbitrary business entity tables or ORM API.
Business persistence tests should select an actual provider, for example UseDbContext with SQLite
in memory, or register business-owned test ports and an appropriate persistence session. NOF.Test does not
pretend that arbitrary domain objects have automatically become persistent.

## Migration

Replace IUnitOfWork and ITransactionManager with IPersistenceSession or a business write store that
composes it. Custom providers must implement both saving and explicit transactions and register a
scoped IPersistenceSession for the native session shared by business ports and transactional Outbox.
This interface change requires no database schema migration.

Replace native adapter dependencies on the removed collaboration interfaces with DbContext/ISession
inside infrastructure, leaving business-owned ports unchanged. Register native model configuration
and the host's native identity integration. Replace AddInMemoryPersistence/AddPersistenceServices with a selected
native provider; the message-only memory default remains available without either ORM package.

The native query/model API change itself does not rename tables or reinterpret data. Review generated
provider migrations before deployment and migrate every tenant database deliberately.

## Persistence errors

Providers translate native optimistic save conflicts to System.Data.DBConcurrencyException and data-save failures to System.Data.DataException, preserving the original cause. Application has no database exception hierarchy. Transaction failures, cancellation and unexpected errors propagate. Native consumer implementations own transaction and idempotency decisions, not generic receipt reconciliation.
