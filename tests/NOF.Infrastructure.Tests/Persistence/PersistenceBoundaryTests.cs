using NOF.Application;
using NOF.Domain;
using Xunit;

namespace NOF.Infrastructure.Tests.Persistence;

public sealed class PersistenceBoundaryTests
{
    [Fact]
    public void CoreAssemblies_DoNotExposeAnOrmFacadeOrDependOnInfrastructure()
    {
        var removed = new[] { "IDbContext", "IDbContextFactory", "IDbContextTransaction", "IRepository`1",
            "IAsyncQueryable`1", "IAsyncQueryExecutor", "UpdateSetters`1", "IUpdateSetters`1",
            "IUnitOfWork", "ITransactionManager", "IPersistenceSessionFactory", "IPersistenceTransaction", "IDbModelBuilder", "IDbContextModelCreatingContributor", "IEntitySet`1", "IProviderQuery`1" };
        foreach (var assembly in new[] { typeof(IPersistenceSession).Assembly, typeof(IValueObject<>).Assembly, typeof(IOutboxStore).Assembly })
        {
            Assert.DoesNotContain(assembly.GetExportedTypes(), type => removed.Contains(type.Name));
            Assert.DoesNotContain(assembly.GetReferencedAssemblies(), reference => reference.Name == "NOF.Infrastructure");
        }
    }

    [Fact]
    public void PersistenceSession_ExposesSaveAndExplicitTransactions()
    {
        var methods = typeof(IPersistenceSession).GetMethods();
        Assert.Equal(2, methods.Length);
        var save = Assert.Single(methods, method => method.Name == nameof(IPersistenceSession.SaveChangesAsync));
        Assert.Equal(typeof(Task), save.ReturnType);
        Assert.Equal(typeof(CancellationToken), Assert.Single(save.GetParameters()).ParameterType);
        var begin = Assert.Single(methods, method => method.Name == nameof(IPersistenceSession.BeginTransactionAsync));
        Assert.Equal(typeof(Task<ITransaction>), begin.ReturnType);
        Assert.Equal(typeof(CancellationToken), Assert.Single(begin.GetParameters()).ParameterType);
    }
}
