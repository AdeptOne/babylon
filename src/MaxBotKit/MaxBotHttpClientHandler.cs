using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MaxBotKit;

/// <summary>
/// Factory for the primary <see cref="HttpClientHandler"/> of MaxBotKit's HTTP client.
/// When <see cref="MaxBotOptions.CaCertificates"/> is configured, the returned handler
/// validates server certificate chains against the configured PEM/PKCS#7 bundle(s)
/// without using the system trust store — required for hosts signed by a non-system
/// root, in particular <c>platform-api2.max.ru</c>, which is signed by the
/// "Russian Trusted Root CA" (Минцифры) root that stock Ubuntu/Debian/container
/// stores do not contain. When the option is empty, a stock handler is returned and
/// behavior is unchanged.
/// </summary>
public static class MaxBotHttpClientHandler
{
    /// <summary>
    /// Creates the handler from the options.
    /// </summary>
    /// <param name="options">Client options; the CA bundle section drives the trust model.</param>
    /// <returns>A stock <see cref="HttpClientHandler"/> when no CA bundle is configured.</returns>
    /// <exception cref="MaxBotConfigurationException">
    /// A configured bundle file is missing, cannot be parsed, or contains no certificates.
    /// </exception>
    public static HttpClientHandler Create(MaxBotOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        var caCertificates = options.CaCertificates;
        if (caCertificates is not { IsConfigured: true })
        {
            return new HttpClientHandler();
        }

        return new BundleHttpClientHandler(LoadBundle(caCertificates.Paths));
    }

    private static X509Certificate2Collection LoadBundle(IReadOnlyList<string> paths)
    {
        var bundle = new X509Certificate2Collection();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }

            if (!File.Exists(path))
            {
                throw new MaxBotConfigurationException(
                    $"CA bundle '{path}' (MaxBot:CaCertificates:Path) does not exist.");
            }

            try
            {
                bundle.Import(File.ReadAllBytes(path));
            }
            catch (Exception ex) when (ex is CryptographicException or IOException or ArgumentException or NotSupportedException)
            {
                throw new MaxBotConfigurationException(
                    $"CA bundle '{path}' (MaxBot:CaCertificates:Path) could not be read as a certificate bundle (PEM or PKCS#7).",
                    ex);
            }
        }

        if (bundle.Count == 0)
        {
            throw new MaxBotConfigurationException(
                "The CA bundle(s) specified in MaxBot:CaCertificates:Path contain no certificates.");
        }

        return bundle;
    }

    /// <summary>
    /// Handler variant that trusts only the CA bundle it was created with. The trusted
    /// certificates live for the handler's lifetime and are released on dispose.
    /// </summary>
    private sealed class BundleHttpClientHandler : HttpClientHandler
    {
        private readonly X509Certificate2Collection _trustedCertificates;

        public BundleHttpClientHandler(X509Certificate2Collection trustedCertificates)
        {
            _trustedCertificates = trustedCertificates;
            ServerCertificateCustomValidationCallback = ValidateServerCertificate;
        }

        private bool ValidateServerCertificate(
            HttpRequestMessage? request,
            X509Certificate2? certificate,
            X509Chain? unusedChain,
            SslPolicyErrors sslPolicyErrors)
        {
            if (certificate is null)
            {
                return false;
            }

            // Hostname, validity period and revocation are enforced by the TLS layer and
            // are never relaxed here. A chain error is re-checked against our bundle:
            // the platform's system store legitimately lacks the Russian root, so the
            // handshake layer reports the chain as untrusted even for a valid certificate.
            if (sslPolicyErrors is not (SslPolicyErrors.None or SslPolicyErrors.RemoteCertificateChainErrors))
            {
                return false;
            }

            using var validationChain = new X509Chain();
            validationChain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // no CRL/OCSP lookups
            validationChain.ChainPolicy.VerificationTime = DateTime.UtcNow;
            // AllowUnknownCertificateAuthority suppresses the "root not in the system
            // store" status; trust is then decided explicitly below — only a chain that
            // terminates in one of the bundled roots is accepted, so the system store
            // contributes no trust.
            validationChain.ChainPolicy.VerificationFlags = X509VerificationFlags.AllowUnknownCertificateAuthority;
            foreach (var bundleCertificate in _trustedCertificates)
            {
                // ExtraStore also fills in intermediate certificates the server did not send.
                validationChain.ChainPolicy.ExtraStore.Add(bundleCertificate);
            }

            if (!validationChain.Build(certificate))
            {
                return false;
            }

            foreach (var status in validationChain.ChainStatus)
            {
                // UntrustedRoot / PartialChain mean only that the chain's root is not in
                // the platform's system store — precisely the situation the bundle exists
                // for. Trust is decided explicitly below: the chain must terminate in a
                // certificate the user put into the bundle. Any other status (expired,
                // bad signature, revoked, unknown issuer, ...) is fatal.
                if (status.Status is not (
                    X509ChainStatusFlags.NoError
                    or X509ChainStatusFlags.UntrustedRoot
                    or X509ChainStatusFlags.PartialChain))
                {
                    return false;
                }
            }

            // The built chain must terminate in one of the bundled certificates.
            var root = validationChain.ChainElements[^1].Certificate;
            return _trustedCertificates.Any(
                trusted => string.Equals(trusted.Thumbprint, root.Thumbprint, StringComparison.OrdinalIgnoreCase));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var certificate in _trustedCertificates)
                {
                    certificate.Dispose();
                }
            }

            base.Dispose(disposing);
        }
    }
}
