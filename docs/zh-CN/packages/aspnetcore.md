# NOF.Hosting.AspNetCore

[English](../../en/packages/aspnetcore.md)

原生 HTTP 操作绑定、OpenAPI 和 Kestrel 双向 TLS。

AddNOF 注册原生 JSON、ProblemDetails 与 OpenAPI 服务，宿主显式调用 UseNOF、MapOpenApi 和功能端点扩展。MapGet<Operation> 等方法保留静态操作标识；Request 绑定输入，Response<T>(status) 替换完整的精确类型响应映射。特殊响应和 SSE 使用原生 TypedResults。执行与 OpenAPI 共用不可变绑定，不执行展示回调以推断结构。void 需要明确的持久化接收端点。

## 安装

```sh
dotnet add package NOF.Hosting.AspNetCore
```

## 用法与边界

- [http-adaptation](../design/http-adaptation.md)
- [configuration-rest](../design/configuration-rest.md)
- [one-way-operations](../design/one-way-operations.md)

在原生宿主选择 Provider，不向 Contract 或 Domain 引入基础设施依赖。参见[完整 Sample](../design/sample-workbench.md)。

## 双向 TLS

添加配置源后、调用 `Build()` 前调用 `AddNOFMutualTls`。它配置一个支持 HTTP/1.1 和 HTTP/2 的 Kestrel HTTPS 监听端点，并在握手时执行双向 TLS（mTLS）。缺少配置段或设置 `Enabled=false` 时，宿主使用原有的监听配置。以下示例要求 Production 启用 mTLS，缺少配置段时也会阻止启动。

```csharp
using NOF.Hosting.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddNOF();
builder.AddNOFMutualTls(required: builder.Environment.IsProduction());
```

部署环境可将证书、私钥和客户端证书颁发机构（CA）证书挂载为 PEM 文件，并通过环境变量传入路径。

```text
MutualTls__CertificatePath=/run/axiops/identity.pem
MutualTls__KeyPath=/run/secrets/axiops-workload-key.pem
MutualTls__ClientCaPath=/run/axiops/identity-ca.pem
MutualTls__ClientUri=spiffe://example.test/workload-peer
MutualTls__Port=8443
```

| `MutualTls` 下的配置项 | 取值 |
| --- | --- |
| `Enabled` | 可选。存在配置段时默认为 true。 |
| `Port`、`BindAddress` | 默认监听所有接口的 8443 端口。可将 `BindAddress` 设为指定接口的 IP 地址。端口设为 0 时由系统分配。 |
| `CertificatePath`、`KeyPath` | PEM 服务端证书（叶证书在前，后接中间证书）及其未加密的 PEM 私钥。私钥在同一文件中时可省略 `KeyPath`。 |
| `ClientCaPath` | 至少包含一个受信客户端根 CA 的 PEM 文件。中间证书可放在此文件中，也可由对端在握手时提供。 |
| `ClientUri` 或 `ClientDnsName` | 恰好配置一项。证书的主题备用名称（SAN）中必须恰好有一项属于所选类型。URI 区分大小写，DNS 名称忽略大小写，两者均要求完整匹配。 |

路径可以是绝对路径，也可以相对于宿主的内容根目录。Kestrel 要求客户端证书显式声明 Client Authentication 扩展密钥用途（EKU），能够建立至配置根 CA 的有效证书链，且 SAN 匹配配置。验证关闭证书下载，并遵从 Kestrel 的吊销检查设置，默认关闭。通过部署的机密挂载更新 PEM 文件后，重启宿主以加载轮换后的证书。

`HttpContext.IsNOFMutualTlsPeer()` 可识别此端点上来自已验证对端的请求。如果应用信任该 mTLS 对端作为反向代理，可以用此方法限定转发头中间件的作用范围。应用继续负责 Cookie 或 Bearer 用户认证。启用 mTLS 时，显式配置的 Kestrel 监听优先于宿主 URL 设置。其他 Kestrel 监听端点各自使用独立传输配置，并共享应用路由。单独开放健康端口时，应将该端口限制在预期的探针路由。

JoinFlow 和 Dpet 可以复用现有的证书、私钥和客户端 CA 配置，将监听注册替换为 `AddNOFMutualTls()`。Reservi 需将 `Certificate`、`PrivateKey`、`Ca` 和 `PeerUri` 分别改为 `CertificatePath`、`KeyPath`、`ClientCaPath` 和 `ClientUri`。Dpet 也需将 `PeerUri` 改为 `ClientUri`。回环健康监听及其路由限制由应用配置。
