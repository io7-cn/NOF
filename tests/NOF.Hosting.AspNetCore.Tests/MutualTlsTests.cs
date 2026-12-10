using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Xunit;

namespace NOF.Hosting.AspNetCore.Tests;

public sealed class MutualTlsTests
{
    private const string ExpectedUri = "spiffe://example.test/gateway";
    private const string ExpectedDns = "gateway.example.test";
    private const string ClientAuthentication = "1.3.6.1.5.5.7.3.2";
    private const string ServerAuthentication = "1.3.6.1.5.5.7.3.1";

    [Theory]
    [InlineData(null)]
    [InlineData("false")]
    public void MissingOrDisabledConfigurationHonorsRequiredMode(string? enabled)
    {
        var builder = WebApplication.CreateBuilder([]);
        if (enabled is not null)
        {
            builder.Configuration["MutualTls:Enabled"] = enabled;
        }

        Assert.False(builder.AddNOFMutualTls());
        Assert.Throws<InvalidOperationException>(() => builder.AddNOFMutualTls(required: true));
    }

    [Theory]
    [InlineData("Enabled", "maybe")]
    [InlineData("Port", "65536")]
    [InlineData("BindAddress", "localhost")]
    [InlineData("ClientUri", "/relative")]
    [InlineData("ClientDnsName", ExpectedDns)]
    [InlineData("CertificatePath", "")]
    [InlineData("KeyPath", "")]
    [InlineData("ClientCaPath", "")]
    public void InvalidConfigurationFailsBeforeStartingKestrel(string key, string value)
    {
        var builder = WebApplication.CreateBuilder([]);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MutualTls:CertificatePath"] = "server.pem",
            ["MutualTls:ClientCaPath"] = "ca.pem",
            ["MutualTls:ClientUri"] = ExpectedUri
        });
        builder.Configuration[$"MutualTls:{key}"] = value;

        Assert.Throws<InvalidOperationException>(() => builder.AddNOFMutualTls());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrustBundleWithoutARootFailsStartup(bool includeIntermediate)
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            using var root = CreateAuthority("root");
            using var intermediate = CreateAuthority("intermediate", root);
            File.WriteAllText(Path.Combine(directory.FullName, "ca.pem"),
                includeIntermediate ? intermediate.ExportCertificatePem() : "");
            var builder = CreateBuilder(directory.FullName, "ClientUri", ExpectedUri);
            Assert.True(builder.AddNOFMutualTls());
            var exception = Assert.Throws<InvalidOperationException>(() => builder.Build());
            Assert.Contains("MutualTls:ClientCaPath", exception.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task KestrelAuthenticatesOnlyTheConfiguredPeer(bool useUri)
    {
        using var authority = CreateAuthority("root");
        using var intermediate = CreateAuthority("intermediate", authority);
        using var unknownAuthority = CreateAuthority("unknown");
        using var server = Issue(intermediate, names => names.AddIpAddress(IPAddress.Loopback), ServerAuthentication);
        var identity = useUri ? ExpectedUri : "GATEWAY.EXAMPLE.TEST";
        using var client = Issue(intermediate, names => addIdentity(names, identity));
        using var wrongAuthority = Issue(unknownAuthority, names => addIdentity(names, identity));
        using var wrongIdentity = Issue(intermediate, names => addIdentity(names,
            useUri ? "spiffe://example.test/Gateway" : "other.example.test"));
        using var noSan = Issue(intermediate, null);
        using var ambiguousIdentity = Issue(intermediate, names =>
        {
            addIdentity(names, identity);
            addIdentity(names, identity);
        });
        using var noClientUsage = Issue(intermediate, names => addIdentity(names, identity), usage: null);
        using var wrongClientUsage = Issue(intermediate, names => addIdentity(names, identity), ServerAuthentication);
        using var expired = Issue(intermediate, names => addIdentity(names, identity), expired: true);

        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var serverPem = server.ExportCertificatePem() + "\n" + intermediate.ExportCertificatePem();
            using var serverKey = server.GetECDsaPrivateKey()!;
            var keyPem = serverKey.ExportPkcs8PrivateKeyPem();
            var clientCaPem = authority.ExportCertificatePem();
            if (!useUri)
            {
                clientCaPem += "\n" + intermediate.ExportCertificatePem();
            }

            File.WriteAllText(Path.Combine(directory.FullName, "ca.pem"), clientCaPem);
            var builder = CreateBuilder(directory.FullName, useUri ? "ClientUri" : "ClientDnsName", useUri ? ExpectedUri : ExpectedDns);
            if (useUri)
            {
                File.WriteAllText(Path.Combine(directory.FullName, "server-key.pem"), keyPem);
                builder.Configuration["MutualTls:KeyPath"] = "server-key.pem";
            }
            else
            {
                serverPem += "\n" + keyPem;
            }

            File.WriteAllText(Path.Combine(directory.FullName, "server.pem"), serverPem);
            var handshakeCount = 0;
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.ConfigureHttpsDefaults(https =>
                {
                    https.ClientCertificateMode = ClientCertificateMode.AllowCertificate;
                    https.ClientCertificateValidation = (_, _, _) => true;
                    https.OnAuthenticate = (_, ssl) =>
                    {
                        Interlocked.Increment(ref handshakeCount);
                        ssl.ClientCertificateRequired = false;
                    };
                });
                options.Listen(IPAddress.Loopback, 0);
            });
            Assert.True(builder.AddNOFMutualTls());
            Assert.True(builder.AddNOFMutualTls(required: true));
            builder.WebHost.UseUrls("http://127.0.0.1:0").PreferHostingUrls(true);
            await using var app = builder.Build();
            app.MapGet("/", (HttpContext context) => context.IsNOFMutualTlsPeer() ? "peer" : "ordinary");
            await app.StartAsync();

            var https = Assert.Single(app.Urls, url => url.StartsWith("https://", StringComparison.Ordinal));
            var http = Assert.Single(app.Urls, url => url.StartsWith("http://", StringComparison.Ordinal));
            using var authenticated = CreateClient(authority, client, useUri ? intermediate : null);
            authenticated.DefaultRequestVersion = useUri ? HttpVersion.Version20 : HttpVersion.Version11;
            authenticated.DefaultVersionPolicy = HttpVersionPolicy.RequestVersionExact;
            Assert.Equal("peer", await authenticated.GetStringAsync(https));
            Assert.True(Volatile.Read(ref handshakeCount) > 0);

            using var ordinary = new HttpClient();
            ordinary.DefaultRequestHeaders.Add("X-Forwarded-Client-Cert", client.Thumbprint);
            Assert.Equal("ordinary", await ordinary.GetStringAsync(http));

            using var anonymous = CreateClient(authority, null, null);
            await Assert.ThrowsAsync<HttpRequestException>(() => anonymous.GetStringAsync(https));
            using var untrusted = CreateClient(authority, wrongAuthority, null);
            await Assert.ThrowsAsync<HttpRequestException>(() => untrusted.GetStringAsync(https));
            foreach (var rejected in new[] { wrongIdentity, noSan, ambiguousIdentity, noClientUsage, wrongClientUsage, expired })
            {
                using var rejectedClient = CreateClient(authority, rejected, intermediate);
                await Assert.ThrowsAsync<HttpRequestException>(() => rejectedClient.GetStringAsync(https));
            }
        }
        finally
        {
            directory.Delete(recursive: true);
        }

        void addIdentity(SubjectAlternativeNameBuilder names, string value)
        {
            if (useUri)
            {
                names.AddUri(new Uri(value));
            }
            else
            {
                names.AddDnsName(value);
            }
        }
    }

    private static WebApplicationBuilder CreateBuilder(string contentRoot, string identityKey, string identity)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = [], ContentRootPath = contentRoot });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MutualTls:Port"] = "0",
            ["MutualTls:BindAddress"] = "127.0.0.1",
            ["MutualTls:CertificatePath"] = "server.pem",
            ["MutualTls:ClientCaPath"] = "ca.pem",
            [$"MutualTls:{identityKey}"] = identity
        });
        return builder;
    }

    private static HttpClient CreateClient(X509Certificate2 root, X509Certificate2? client, X509Certificate2? intermediate)
    {
        var options = new SslClientAuthenticationOptions
        {
            CertificateChainPolicy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                CustomTrustStore = { root },
                RevocationMode = X509RevocationMode.NoCheck,
                DisableCertificateDownloads = true
            }
        };
        if (client is not null)
        {
            var chain = intermediate is null ? new X509Certificate2Collection() : new X509Certificate2Collection(intermediate);
            options.ClientCertificateContext = SslStreamCertificateContext.Create(client, chain, offline: true);
        }

        return new HttpClient(new SocketsHttpHandler { SslOptions = options, UseProxy = false });
    }

    private static X509Certificate2 CreateAuthority(string name, X509Certificate2? issuer = null)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={name} {Guid.NewGuid()}", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, true, issuer is null ? 1 : 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var now = DateTimeOffset.UtcNow;
        if (issuer is null)
        {
            return request.CreateSelfSigned(now.AddDays(-3), now.AddDays(3));
        }

        using var certificate = request.Create(issuer, now.AddDays(-2), now.AddDays(2), RandomNumberGenerator.GetBytes(16));
        return certificate.CopyWithPrivateKey(key);
    }

    private static X509Certificate2 Issue(X509Certificate2 issuer, Action<SubjectAlternativeNameBuilder>? addNames,
        string? usage = ClientAuthentication, bool expired = false)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest($"CN={ExpectedDns}", key, HashAlgorithmName.SHA256);
        if (addNames is not null)
        {
            var names = new SubjectAlternativeNameBuilder();
            addNames(names);
            request.CertificateExtensions.Add(names.Build());
        }

        if (usage is not null)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new(usage) }, true));
        }

        var now = DateTimeOffset.UtcNow;
        using var certificate = request.Create(issuer, now.AddDays(-1), now.AddHours(expired ? -1 : 1), RandomNumberGenerator.GetBytes(16));
        using var withKey = certificate.CopyWithPrivateKey(key);
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pkcs12), null, X509KeyStorageFlags.Exportable);
    }
}
