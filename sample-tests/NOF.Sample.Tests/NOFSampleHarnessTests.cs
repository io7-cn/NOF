using Microsoft.EntityFrameworkCore;
using NOF.Application;
using NOF.Contract;
using NOF.Hosting;
using NOF.Infrastructure;
using NOF.Infrastructure.EntityFrameworkCore;
using NOF.Sample.Application;
using NOF.Sample.Application.Entities;
using NOF.Test;
using Xunit;

namespace NOF.Sample.Tests;

public sealed class NOFSampleHarnessTests
{
    [Fact]
    public async Task ExpectedFailures_ShouldReturnDeclaredCasesAndTypedData_WithoutDomainExceptions()
    {
        await using var host = await CreateHostAsync();
        var invalid = await host.CallAsync(
            static (services, context, ct) => NOFSampleService.CreateConfigNode.InvokeAsync(services,
                new CreateConfigNodeRequest { Name = " " }, context, ct));
        Assert.NotEmpty(Assert.IsType<NOFSampleService.CreateConfigNode.InvalidInput>(InvocationResult.Value(invalid)).Detail);

        var parent = await host.CallAsync(
            static (services, context, ct) => NOFSampleService.CreateConfigNode.InvokeAsync(services,
                new CreateConfigNodeRequest { Name = "checked-parent" }, context, ct));
        var id = Assert.IsType<CreatedConfigNode>(InvocationResult.Value(parent)).Id;
        var child = await host.CallAsync(
            (services, context, ct) => NOFSampleService.CreateConfigNode.InvokeAsync(services,
                new CreateConfigNodeRequest { Name = "checked-child", ParentId = id }, context, ct));
        Assert.IsType<CreatedConfigNode>(InvocationResult.Value(child));
        var deleted = await host.CallAsync(
            (services, context, ct) => NOFSampleService.DeleteConfigNode.InvokeAsync(services,
                new DeleteConfigNodeRequest { Id = id }, context, ct));
        Assert.Equal(id, Assert.IsType<NOFSampleService.DeleteConfigNode.HasChildren>(InvocationResult.Value(deleted)).Error.NodeId);
    }

    [Fact]
    public async Task ServerInvocationHarness_ShouldCreateRootNode_AndQueryItBack()
    {
        await using var host = await CreateHostAsync();

        var createResult = await host.CallAsync(
            static (services, context, cancellationToken) => NOFSampleService.CreateConfigNode.InvokeAsync(services,
                new CreateConfigNodeRequest { Name = "root-a" },
                context,
                cancellationToken),
            configure: scope => scope
                .SetTenant("tenant-a")
                .SetUser("user-1", "Alice"));

        Assert.NotNull(Assert.IsType<CreatedConfigNode>(InvocationResult.Value(createResult)));

        var roots = await host.CallAsync(
            static (services, context, cancellationToken) => NOFSampleService.GetRootConfigNodes.InvokeAsync(services,
                new GetRootConfigNodesRequest(),
                context,
                cancellationToken),
            configure: scope => scope
                .SetTenant("tenant-a")
                .SetUser("user-1", "Alice"));

        Assert.NotNull(roots);
        var root = Assert.Single(Assert.IsType<GetRootConfigNodesResponse>(roots).Nodes);
        Assert.Equal("root-a", root.Name);
        Assert.Null(root.ParentId);
    }

    [Fact]
    public async Task ServerInvocationHarness_ShouldPersistTenantData_AndTriggerInMemoryProjection()
    {
        await using var host = await CreateHostAsync();

        var parentId = await host.ExecuteAsync(async scope =>
        {
            scope.SetTenant("tenant-b")
                .SetUser("user-2", "Bob");

            var createParent = await scope.CallAsync(
                (services, context, cancellationToken) => NOFSampleService.CreateConfigNode.InvokeAsync(services,
                    new CreateConfigNodeRequest { Name = "parent-b" },
                    context,
                    cancellationToken));
            Assert.NotNull(Assert.IsType<CreatedConfigNode>(InvocationResult.Value(createParent)));

            var roots = await scope.CallAsync(
                (services, context, cancellationToken) => NOFSampleService.GetRootConfigNodes.InvokeAsync(services,
                    new GetRootConfigNodesRequest(),
                    context,
                    cancellationToken));
            var root = Assert.Single(Assert.IsType<GetRootConfigNodesResponse>(roots).Nodes);

            var createChild = await scope.CallAsync(
                (services, context, cancellationToken) => NOFSampleService.CreateConfigNode.InvokeAsync(services,
                    new CreateConfigNodeRequest { Name = "child-b", ParentId = root.Id },
                    context,
                    cancellationToken));
            Assert.NotNull(Assert.IsType<CreatedConfigNode>(InvocationResult.Value(createChild)));

            return root.Id;
        });

        await host.ExecuteAsync(async scope =>
        {
            scope.SetTenant("tenant-b")
                .SetUser("user-2", "Bob");

            var parent = await scope.CallAsync(
                (services, context, cancellationToken) => NOFSampleService.GetConfigNodeById.InvokeAsync(services,
                    new GetConfigNodeByIdRequest { Id = parentId },
                    context,
                    cancellationToken));

            Assert.NotNull(Assert.IsType<GetConfigNodeByIdResponse>(InvocationResult.Value(parent)));
            Assert.Equal("parent-b", Assert.IsType<GetConfigNodeByIdResponse>(InvocationResult.Value(parent))!.Node.Name);

            var projection = await scope.GetRequiredService<DbContext>()
                .Set<ConfigNodeChildren>()
                .FirstOrDefaultAsync(entity => entity.NodeId == ConfigNodeId.From(parentId));

            Assert.NotNull(projection);
            Assert.Single(projection.ChildrenIds);
        });
    }

    [Fact]
    public async Task ConfigNodeStore_BeginsTransactionsOnTheScopedProviderSession()
    {
        await using var host = await CreateHostAsync();
        await host.ExecuteAsync(async scope =>
        {
            scope.SetTenant("tenant-store");
            var store = scope.GetRequiredService<IConfigNodeStore>();
            Assert.Same(store, scope.GetRequiredService<IConfigNodeRepository>());
            Assert.IsType<EfCoreUnitOfWork>(scope.GetRequiredService<IPersistenceSession>());

            var dbContext = scope.GetRequiredService<DbContext>();
            await using (await store.BeginTransactionAsync())
            {
                Assert.NotNull(dbContext.Database.CurrentTransaction);
            }
            Assert.Null(dbContext.Database.CurrentTransaction);
        });
    }

    private static Task<NOFTestHost> CreateHostAsync()
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder().AddNOFTest();
        var database = $"harness-{Guid.NewGuid():N}";
        builder.UseDbContext<RestConfigDbContext>((creation, ef) =>
            ef.UseSqlite($"Data Source={database}-{creation.TenantId};Mode=Memory;Cache=Shared"));
        builder.AddApplicationPartOf<NOFSampleService>();
        builder.AddApplicationPart(typeof(SampleHarnessMappings).Assembly);
        builder.AddApplicationPart(typeof(Persistence.ConfigNodePersistence).Assembly);
        builder.AddApplicationService<NOFSampleService>();

        return Task.FromResult(builder.BuildTestHost());
    }
}

[Mappable<ConfigFile, ConfigFileDto>]
[Mappable<ConfigNode, ConfigNodeDto>]
public static partial class SampleHarnessMappings;
