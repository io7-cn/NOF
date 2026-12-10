using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Https;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Formats.Asn1;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NOF.Hosting.AspNetCore;

/// <summary>Configures a Kestrel listener that authenticates TLS peers against a private CA and an expected identity.</summary>
public static class MutualTlsExtensions
{
    private const string ClientAuthentication = "1.3.6.1.5.5.7.3.2";
    private const string SubjectAlternativeName = "2.5.29.17";
    private static readonly AuthenticatedPeer Peer = new();
    private static readonly object RegistrationKey = new();

    extension(WebApplicationBuilder builder)
    {
        /// <summary>Adds a mutual TLS listener from the host's <c>MutualTls</c> configuration section.</summary>
        /// <param name="required">Whether missing or disabled mutual TLS configuration should fail startup.</param>
        /// <returns>Whether the listener is configured.</returns>
        /// <exception cref="InvalidOperationException">The configuration is invalid, or is required and missing or disabled.</exception>
        public bool AddNOFMutualTls(bool required = false)
        {
            ArgumentNullException.ThrowIfNull(builder);
            var properties = ((IHostApplicationBuilder)builder).Properties;
            if (properties.ContainsKey(RegistrationKey))
            {
                return true;
            }

            var section = builder.Configuration.GetSection("MutualTls");
            var enabled = true;
            if (section["Enabled"] is { } enabledValue && !bool.TryParse(enabledValue, out enabled))
            {
                throw new InvalidOperationException("MutualTls:Enabled must be true or false.");
            }

            if (!section.Exists() || !enabled)
            {
                if (required)
                {
                    throw new InvalidOperationException("MutualTls must be configured and enabled for this host.");
                }

                return false;
            }

            var port = 8443;
            if (section["Port"] is { } portValue &&
                (!int.TryParse(portValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out port) || port is < 0 or > 65535))
            {
                throw new InvalidOperationException("MutualTls:Port must be between 0 and 65535.");
            }

            IPAddress? bindAddress = null;
            if (section["BindAddress"] is { } address && !IPAddress.TryParse(address, out bindAddress))
            {
                throw new InvalidOperationException("MutualTls:BindAddress must be an IP address.");
            }

            var clientUri = section["ClientUri"];
            var clientDnsName = section["ClientDnsName"];
            if (clientUri is not null
                ? clientDnsName is not null || !Uri.IsWellFormedUriString(clientUri, UriKind.Absolute)
                : Uri.CheckHostName(clientDnsName) != UriHostNameType.Dns)
            {
                throw new InvalidOperationException("MutualTls requires exactly one valid ClientUri or ClientDnsName.");
            }

            var identity = clientUri ?? clientDnsName!;
            var matchUri = clientUri is not null;
            var contentRoot = builder.Environment.ContentRootPath;
            var certificatePath = Path.GetFullPath(getRequired("CertificatePath"), contentRoot);
            var caPath = Path.GetFullPath(getRequired("ClientCaPath"), contentRoot);
            var keyPath = section["KeyPath"] is null ? null : Path.GetFullPath(getRequired("KeyPath"), contentRoot);
            builder.Services.AddSingleton(_ => new ListenerCertificates(certificatePath, keyPath, caPath));
            builder.Services.AddTransient<IStartupFilter, PreserveKestrelListeners>();
            builder.WebHost.ConfigureKestrel(options =>
            {
                var certificates = options.ApplicationServices.GetRequiredService<ListenerCertificates>();
                if (bindAddress is null)
                {
                    options.ListenAnyIP(port, configureListener);
                }
                else
                {
                    options.Listen(bindAddress, port, configureListener);
                }

                void configureListener(ListenOptions listener)
                {
                    listener.Protocols = HttpProtocols.Http1AndHttp2;
                    listener.UseHttps(https =>
                    {
                        https.ServerCertificate = certificates.ServerCertificate;
                        https.ServerCertificateChain = certificates.ServerChain;
                        https.ServerCertificateSelector = null;
                        https.ClientCertificateMode = ClientCertificateMode.RequireCertificate;
                        https.ClientCertificateValidation = (certificate, _, errors) =>
                            errors == SslPolicyErrors.None && Authorizes(certificate, identity, matchUri);
                        var configureHandshake = https.OnAuthenticate;
                        https.OnAuthenticate = (connection, ssl) =>
                        {
                            var serverContext = ssl.ServerCertificateContext;
                            configureHandshake?.Invoke(connection, ssl);
                            ssl.ServerCertificate = certificates.ServerCertificate;
                            ssl.ServerCertificateContext = serverContext;
                            ssl.ServerCertificateSelectionCallback = null;
                            ssl.ClientCertificateRequired = true;
                            ssl.RemoteCertificateValidationCallback = null;
                            ssl.CertificateChainPolicy = certificates.CreateClientChainPolicy(ssl.CertificateRevocationCheckMode);
                            ssl.AllowTlsResume = false;
                        };
                    });
                    listener.Use(next => connection =>
                    {
                        connection.Features.Set(Peer);
                        return next(connection);
                    });
                }
            });

            properties[RegistrationKey] = true;
            return true;

            string getRequired(string key) => section[key] is { } value && !string.IsNullOrWhiteSpace(value)
                ? value
                : throw new InvalidOperationException($"MutualTls:{key} is required.");
        }
    }

    extension(HttpContext context)
    {
        /// <summary>Reports whether this request arrived on the NOF listener after a successful mutual TLS handshake.</summary>
        public bool IsNOFMutualTlsPeer() => context.Features.Get<AuthenticatedPeer>() is not null;
    }

    private static bool Authorizes(X509Certificate2 certificate, string expectedIdentity, bool matchUri)
    {
        try
        {
            if (!certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>().Any(extension =>
                    extension.EnhancedKeyUsages.Cast<Oid>().Any(usage => usage.Value == ClientAuthentication)) ||
                certificate.Extensions[SubjectAlternativeName] is not { } alternativeName)
            {
                return false;
            }

            var input = new AsnReader(alternativeName.RawData, AsnEncodingRules.DER);
            var names = input.ReadSequence();
            input.ThrowIfNotEmpty();
            var expectedTag = new Asn1Tag(TagClass.ContextSpecific, matchUri ? 6 : 2);
            var comparison = matchUri ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            var matched = false;
            while (names.HasData)
            {
                if (!names.PeekTag().HasSameClassAndValue(expectedTag))
                {
                    names.ReadEncodedValue();
                    continue;
                }

                if (matched || !string.Equals(names.ReadCharacterString(UniversalTagNumber.IA5String, expectedTag),
                        expectedIdentity, comparison))
                {
                    return false;
                }

                matched = true;
            }

            return matched;
        }
        catch (AsnContentException)
        {
            return false;
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    // Keep the connection marker private so callers can only consume it through IsNOFMutualTlsPeer.
    private sealed class AuthenticatedPeer;

    private sealed class PreserveKestrelListeners : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            // Hosting has loaded URL settings here, and Kestrel has yet to bind its listeners.
            if (app.ServerFeatures.Get<IServerAddressesFeature>() is { } addresses)
            {
                addresses.PreferHostingUrls = false;
            }

            next(app);
        };
    }

    private sealed class ListenerCertificates : IDisposable
    {
        private readonly X509Certificate2Collection _clientAuthorities = new();
        private readonly X509Certificate2[] _clientRoots;

        public ListenerCertificates(string certificatePath, string? keyPath, string caPath)
        {
            try
            {
                _clientAuthorities.ImportFromPemFile(caPath);
                _clientRoots = _clientAuthorities.Where(certificate => certificate.SubjectName.RawData.AsSpan()
                    .SequenceEqual(certificate.IssuerName.RawData)).ToArray();
                if (_clientRoots.Length == 0 || _clientAuthorities.Any(certificate =>
                        !certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(constraints => constraints.CertificateAuthority)))
                {
                    throw new InvalidOperationException("MutualTls:ClientCaPath must contain a PEM bundle of CA certificates with at least one root CA.");
                }

                var serverPem = File.ReadAllText(certificatePath);
                using var certificateWithKey = X509Certificate2.CreateFromPem(serverPem,
                    keyPath is null ? serverPem : File.ReadAllText(keyPath));
                ServerChain.ImportFromPem(serverPem);
                using var leaf = ServerChain[0];
                ServerChain.RemoveAt(0);
                ServerCertificate = LoadServerCertificate(certificateWithKey);
            }
            catch
            {
                DisposeBundles();
                throw;
            }
        }

        public X509Certificate2 ServerCertificate { get; }

        public X509Certificate2Collection ServerChain { get; } = new();

        public X509ChainPolicy CreateClientChainPolicy(X509RevocationMode revocationMode)
        {
            var policy = new X509ChainPolicy
            {
                TrustMode = X509ChainTrustMode.CustomRootTrust,
                RevocationMode = revocationMode,
                DisableCertificateDownloads = true
            };
            policy.CustomTrustStore.AddRange(_clientRoots);
            policy.ExtraStore.AddRange(_clientAuthorities);
            policy.ApplicationPolicy.Add(new Oid(ClientAuthentication));
            return policy;
        }

        public void Dispose()
        {
            ServerCertificate.Dispose();
            DisposeBundles();
        }

        private void DisposeBundles()
        {
            foreach (var certificate in ServerChain.Concat(_clientAuthorities))
            {
                certificate.Dispose();
            }
        }

        private static X509Certificate2 LoadServerCertificate(X509Certificate2 certificate)
        {
            if (!OperatingSystem.IsWindows())
            {
                return new X509Certificate2(certificate);
            }

            // Schannel requires an OS-managed private key for the handshake.
            var pfx = certificate.Export(X509ContentType.Pkcs12);
            try
            {
                return X509CertificateLoader.LoadPkcs12(pfx, null);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(pfx);
            }
        }
    }
}
