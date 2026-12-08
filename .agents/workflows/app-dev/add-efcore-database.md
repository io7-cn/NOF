---
description: Configure the NOF Entity Framework Core provider with PostgreSQL, migrations, tenancy, and soft delete
---

# Add EF Core Database with PostgreSQL

## 1. Add Packages to the Host

```bash
dotnet add package NOF.Infrastructure.EntityFrameworkCore
dotnet add package Npgsql.EntityFrameworkCore.PostgreSQL
```

`NOF.Infrastructure.EntityFrameworkCore` is the package that contains `NOFDbContext` and `UseDbContext<T>()`; those APIs are not in the core `NOF.Infrastructure` package.

## 2. Create the Host DbContext

```csharp
using Microsoft.EntityFrameworkCore;
using NOF.Infrastructure.EntityFrameworkCore;

public sealed class AppDbContext(DbContextOptions<AppDbContext> options)
    : NOFDbContext(options)
{
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Order>(entity =>
        {
            entity.ToTable("Orders");
            entity.HasKey(order => order.Id);
        });
    }
}
```

Always call `base.OnModelCreating(modelBuilder)` so registered NOF model contributors are applied.

String-backed value objects should declare `[ValueObjectLength]` in domain code. The provider uses that metadata for maximum length; avoid duplicating `HasMaxLength(...)`.

## 3. Register the Provider

```csharp
using Microsoft.EntityFrameworkCore;
using NOF.Hosting;
using NOF.Infrastructure;
using NOF.Infrastructure.EntityFrameworkCore;

builder.UseDbContext<AppDbContext>((creation, ef) => ef.UseNpgsql(
        DbConnectionStringTemplateResolver.ResolveTenantId(builder.Configuration.GetConnectionString("postgres")
            ?? throw new InvalidOperationException("Connection string 'postgres' not found."), creation.TenantId)))
    .ConfigureNOFDbContextOptions(nof =>
    {
        nof.TenantMode = TenantMode.DatabasePerTenant;
        nof.SoftDeleteEnabled = true;
    })
    .MigrateOnStart();
```

For database-per-tenant mode, the connection string may contain `{tenantId}`. The host database and every tenant database deliberately use the same model, migration chain, and schema. Tenant databases must accept tables used only by host-level features as a potentially empty schema superset; inbox and outbox tables may still contain tenant-scoped messages. Shared-database mode adds tenant shadow state and filters to every supported root entity. Soft delete is disabled by default; enable it explicitly with `ConfigureNOFDbContextOptions(nof => nof.SoftDeleteEnabled = true)` for the context or `HasSoftDelete()` for an individual root entity.

When a static template is insufficient, resolve the connection in the native callback:

```csharp
builder.UseDbContext<AppDbContext>((creation, ef) =>
{
    var catalog = creation.Services.GetRequiredService<ITenantDatabaseCatalog>();
    ef.UseNpgsql(catalog.GetConnectionString(creation.DbContextType, creation.TenantId));
})
.ConfigureNOFDbContextOptions(nof => nof.TenantMode = TenantMode.DatabasePerTenant)
.MigrateOnStart();
```

The resolver runs once per context creation with the normalized tenant ID and current scoped services. Keep remote secret or catalog access cached because context creation is synchronous.

## 4. Configure the Connection String

```json
{
  "ConnectionStrings": {
    "postgres": "Host=localhost;Database=myapp;Username=postgres;Password=postgres"
  }
}
```

## 5. Create and Apply Migrations

```bash
dotnet tool install --global dotnet-ef
dotnet ef migrations add InitialCreate --project MyApp --startup-project MyApp --context AppDbContext
dotnet ef database update --project MyApp --startup-project MyApp --context AppDbContext
```

`MigrateOnStart()` adds a host initialization step that applies migrations before later components such as OIDC client bootstrapping.

## Application-Layer Usage

Application write handlers can inject a business store that composes the aggregate repository and IPersistenceSession. The host implements it using the scoped EF Core context and provider session.

```csharp
public interface IOrderStore : IOrderRepository, IPersistenceSession
{
}

public sealed class CreateOrder(IOrderStore orders) : OrderService.CreateOrder
{
    public override async Task<Empty> HandleAsync(
        CreateOrderRequest request,
        Context context,
        CancellationToken cancellationToken)
    {
        var order = Order.Create(EmailAddress.From(request.CustomerEmail));
        orders.Add(order);
        await orders.SaveChangesAsync(cancellationToken);
        return Empty.Instance;
    }
}
```
