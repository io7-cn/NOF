# 聚合仓储与原生持久化

[English](../../en/design/persistence-boundaries.md) · [开发指南](../README.md)

Domain 声明聚合专用仓储接口。Application 声明 DTO 查询端口和独立于 Provider 的 IPersistenceSession。
业务写入 Store 可以组合聚合仓储与持久化会话。宿主通过选定 Provider 的原生 API 实现业务端口。

```csharp
public interface IConfigNodeRepository
{
    Task<ConfigNode?> GetAsync(ConfigNodeId id, CancellationToken ct = default);
    void Add(ConfigNode node);
    void Remove(ConfigNode node);
}

// Application 写入端口
public interface IConfigNodeStore : IConfigNodeRepository, IPersistenceSession
{
}
```

示例中的写入 Handler 注入 IConfigNodeStore，在暂存变更后保存一次。适配器通过作用域内的 DbContext 执行原生查询，
并把保存和开启事务委托给 Provider 的 IPersistenceSession。宿主通过业务端口注册适配器，由 Provider 注册
IPersistenceSession。使用 `[AutoInject]` 时，通过 `RegisterTypes` 显式列出业务端口，排除继承的 IPersistenceSession。
DTO 查询和层级投影暂存各有独立端口。存在性预检查不能替代数据库的唯一性或并发约束。

## 共享持久化会话

IPersistenceSession.SaveChangesAsync 返回 Task，不传播 Provider 的变更计数。BeginTransactionAsync 返回提供
异步提交、回滚与释放的 ITransaction。在显式事务内，保存负责将变更写入事务，提交后变更才持久化。释放或回滚
未完成的事务，并在重试前丢弃当前作用域。提交结果不确定时应进行幂等恢复。

通过业务 Store 保存会写入会话中暂存的全部变更，包括共享该会话的其他端口和 Outbox 的变更。跨多个写入端口
或只暂存 Outbox 消息的 Handler 可以直接注入 IPersistenceSession 并统一保存一次。

原生持久化保留 IOutboxStore 与业务共享的持久化会话，不再提供 Inbox Store、收件、认领或消费模型。消息端点不要求数据库，业务 Handler/Filter 决定保存、事务和原子幂等约束。EF/NHibernate Outbox 保留有界认领、租户隔离、延迟、租约恢复和所有权校验。部署前解决旧 Inbox 工作并审查防护删表迁移，见 [Outbox 与迁移](transactional-outbox.md)。

## 原生 Provider 实现

应用层 IPersistenceSession 提供保存和显式事务。Provider 通过原生 API 执行查询、更新和建模。原有的跨 ORM 会话工厂、
实体集合、查询与建模 API，以及基于反射的内存 ORM 已移除。

EF 模型扩展在 EF Provider 包中实现 IEFCoreModelConfiguration.Configure(ModelBuilder)，直接使用原生 EF API。
NHibernate 扩展注册 Action<ModelMapper> 回调，直接使用原生 Mapping By Code。值对象转换，以及 EF 的长度、集合、
租户和软删除约定继续由 Provider 提供。Application 不注入模型配置或原生会话。

## 身份持久化

OIDC 协议与存储集成包已移除，宿主直接使用上游方案。Sample 通过原生认证处理器接入 Keycloak，身份数据由提供者持有。活动 EF 模型不再包含 OpenIddict 实体；模型迁移保留历史物理身份表，后续清理由独立的数据保留决策确定。见[宿主装配与身份迁移](host-composition.md)。

## 内存消息与测试

消息能力在未选择原生 Provider 时使用开发用内存后端。AddInMemoryMessagingPersistence 注册宿主内、按租户分区的状态和作用域消息持久化会话；
AddOutbox 在未选择原生 Provider 或自定义 Store 时使用它。消息能力及 Worker 仍按需开启，
原生 Provider、自定义 Store 与能力装配的前后顺序均受支持。

此后端只保存发件意图，可原子提交暂存消息，并提供租户隔离与领取者校验；不再提供任意业务实体表或
ORM API。业务持久化测试应选择真实 Provider，例如 UseDbContext 配合内存 SQLite，或者注册业务专用测试端口与
适当的持久化会话。NOF.Test 不会自动将任意领域对象变为持久化实体。

## 迁移

将 IUnitOfWork 和 ITransactionManager 替换为 IPersistenceSession，或替换为组合该会话的业务写入 Store。
自定义 Provider 必须实现保存与显式事务，并为业务端口和事务性 Outbox 共享的原生会话注册作用域
IPersistenceSession。这项接口变更无需数据库结构迁移。

基础设施适配器将被移除的协作接口依赖改为原生 DbContext/ISession，业务端口保持不变；注册原生模型配置与可选
原生身份集成。AddInMemoryPersistence/AddPersistenceServices 改为明确选择原生 Provider；消息专用内存默认实现无需 ORM 包。

原生查询与建模 API 改造本身不重命名表或重新解释数据。部署前审查 Provider 迁移，并明确升级每个租户数据库。

## 持久化异常

Provider 将原生乐观并发保存失败转换为 System.Data.DBConcurrencyException，将数据保存失败转换为 System.Data.DataException，并保留原始原因。Application 不定义数据库异常体系。事务失败、取消及意外异常原样传播；消费端业务自行决定事务与幂等策略，不经过通用收件去重。
