# NOF.Hosting.AspNetCore

[简体中文](../../zh-CN/packages/aspnetcore.md)

Native HTTP operation binding, OpenAPI, and mutual TLS for Kestrel.

AddNOF registers native JSON, ProblemDetails and OpenAPI services. Call UseNOF, MapOpenApi and feature mapping extensions explicitly. MapGet<Operation> and related methods preserve static operation identity; Request rules bind inputs and Response<T>(status) replaces a complete exact-type response map. Native TypedResults handles special responses and SSE. Runtime execution and OpenAPI use the same immutable binding without executing user presentation callbacks. Void requires an explicit durable-acceptance endpoint.

## Installation

```sh
dotnet add package NOF.Hosting.AspNetCore
```

## Usage and boundaries

- [http-adaptation](../design/http-adaptation.md)
- [configuration-rest](../design/configuration-rest.md)
- [one-way-operations](../design/one-way-operations.md)

Select providers in the native host; do not add infrastructure dependencies to Contract or Domain. See [the complete Sample](../design/sample-workbench.md).

## Mutual TLS

Call `AddNOFMutualTls` before `Build()`, after adding configuration providers. It configures a Kestrel HTTPS listener for mutual TLS (mTLS) with HTTP/1.1 and HTTP/2. An absent section or `Enabled=false` leaves the host on its ordinary listeners. The example requires mTLS in Production, including when the section is missing.

```csharp
using NOF.Hosting.AspNetCore;

var builder = WebApplication.CreateBuilder(args);
builder.AddNOF();
builder.AddNOFMutualTls(required: builder.Environment.IsProduction());
```

For a deployment that mounts its certificate, key, and client certificate authorities (CAs) as PEM files, set these environment variables:

```text
MutualTls__CertificatePath=/run/axiops/identity.pem
MutualTls__KeyPath=/run/secrets/axiops-workload-key.pem
MutualTls__ClientCaPath=/run/axiops/identity-ca.pem
MutualTls__ClientUri=spiffe://example.test/workload-peer
MutualTls__Port=8443
```

| Setting under `MutualTls` | Value |
| --- | --- |
| `Enabled` | Optional. Defaults to true when the section exists. |
| `Port`, `BindAddress` | Default to port 8443 on all interfaces. Set `BindAddress` to an IP address to bind a specific interface. Port 0 selects an available port. |
| `CertificatePath`, `KeyPath` | PEM server certificate followed by any intermediates, and its unencrypted PEM private key. Omit `KeyPath` if the key is in the same file. |
| `ClientCaPath` | PEM bundle containing at least one trusted client root CA. Include intermediates here or have the peer supply them during the handshake. |
| `ClientUri` or `ClientDnsName` | Supply exactly one. The certificate must have exactly one subject alternative name (SAN) entry of the selected type. URI matching is ordinal and DNS matching is case-insensitive. Both require a full name match. |

Paths may be absolute or relative to the host content root. Kestrel requires a client certificate with explicit Client Authentication extended key usage (EKU), a valid chain to a configured root CA, and the configured SAN. Validation disables certificate downloads and honors Kestrel's revocation setting, which defaults to disabled. Replace PEM files through the deployment's secret mounts and restart the host to load rotated credentials.

`HttpContext.IsNOFMutualTlsPeer()` identifies requests from a verified peer on this listener. Use it to scope forwarded-header middleware if the application trusts its mTLS peer as a reverse proxy. The application continues to own cookie or bearer authentication. When mTLS is enabled, explicit Kestrel listeners take precedence over the hosting URL settings. Additional Kestrel listeners use their own transport settings and share the app's routing, so restrict a separate health port to its intended probe endpoints.

JoinFlow and Dpet can reuse their existing certificate, key, and client CA settings and switch their listener registration to `AddNOFMutualTls()`. For Reservi, rename `Certificate` to `CertificatePath`, `PrivateKey` to `KeyPath`, `Ca` to `ClientCaPath`, and `PeerUri` to `ClientUri`. Dpet also renames `PeerUri` to `ClientUri`. Keep any loopback health listener and its route restrictions in the application.
