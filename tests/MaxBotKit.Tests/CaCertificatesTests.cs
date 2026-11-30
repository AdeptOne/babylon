using System.Diagnostics;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Xunit;

namespace MaxBotKit.Tests;

/// <summary>
/// A throwaway local PKI built with the system openssl CLI: EC P-256 root CAs and
/// server leaves issued by them, all material on disk under a temp directory.
/// No network access is involved. When the openssl binary is not available on the
/// machine, <see cref="IsOpenSslAvailable"/> returns false and the dependent tests
/// return early.
/// </summary>
internal sealed class TestPki : IDisposable
{
    private readonly string _directory;

    private TestPki(string directory)
    {
        _directory = directory;
    }

    /// <summary>Creates the scratch PKI instance.</summary>
    public static TestPki Create()
    {
        var directory = Directory.CreateTempSubdirectory("maxbotkit-pki-").FullName;
        return new TestPki(directory);
    }

    /// <summary>True when the openssl CLI can be executed on this machine.</summary>
    public static bool IsOpenSslAvailable()
    {
        try
        {
            var process = Process.Start(new ProcessStartInfo("openssl", "version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
            if (process is null)
            {
                return false;
            }

            using (process)
            {
                return process.WaitForExit(5_000) && process.ExitCode == 0;
            }
        }
        catch
        {
            return false;
        }
    }

    public string FilePath(string name) => Path.Combine(_directory, name);

    /// <summary>Generates a self-signed EC root CA; returns the path to its PEM.</summary>
    public string NewRootCa(string name, string commonName)
    {
        var key = FilePath($"{name}.key");
        var pem = FilePath($"{name}.pem");
        Run("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", key);
        Run("req", "-new", "-x509", "-key", key, "-out", pem, "-days", "30",
            "-subj", $"/CN={commonName}",
            "-addext", "basicConstraints=critical,CA:TRUE",
            "-addext", "keyUsage=critical,keyCertSign,cRLSign",
            "-addext", "subjectKeyIdentifier=hash");
        return pem;
    }

    /// <summary>
    /// Generates a CA intermediate (CA:TRUE, pathlen:0) issued by the given CA;
    /// returns the path to the intermediate PEM.
    /// </summary>
    public string NewIntermediateCa(string name, string issuerPem, string issuerKey, string commonName)
    {
        var key = FilePath($"{name}.key");
        var csr = FilePath($"{name}.csr");
        var pem = FilePath($"{name}.pem");
        var ext = FilePath($"{name}.ext");
        File.WriteAllText(ext,
            "basicConstraints=critical,CA:TRUE,pathlen:0\n" +
            "keyUsage=critical,keyCertSign,cRLSign\n" +
            "subjectKeyIdentifier=hash\n");

        Run("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", key);
        Run("req", "-new", "-key", key, "-out", csr, "-subj", $"/CN={commonName}");
        Run("x509", "-req", "-in", csr,
            "-CA", issuerPem, "-CAkey", issuerKey, "-CAcreateserial",
            "-out", pem, "-days", "30", "-extfile", ext);
        return pem;
    }

    /// <summary>
    /// Generates a server leaf (SAN + serverAuth EKU) issued by the given CA;
    /// returns the path to the leaf PEM.
    /// </summary>
    public string NewServerLeaf(string name, string issuerPem, string issuerKey, string host)
    {
        var key = FilePath($"{name}.key");
        var csr = FilePath($"{name}.csr");
        var pem = FilePath($"{name}.pem");
        var ext = FilePath($"{name}.ext");
        File.WriteAllText(ext,
            "basicConstraints=CA:FALSE\n" +
            "keyUsage=digitalSignature\n" +
            "extendedKeyUsage=serverAuth\n" +
            $"subjectAltName=DNS:{host}\n");

        Run("ecparam", "-name", "prime256v1", "-genkey", "-noout", "-out", key);
        Run("req", "-new", "-key", key, "-out", csr, "-subj", $"/CN={host}");
        Run("x509", "-req", "-in", csr,
            "-CA", issuerPem, "-CAkey", issuerKey, "-CAcreateserial",
            "-out", pem, "-days", "30", "-extfile", ext);
        return pem;
    }

    /// <summary>Loads the first PEM certificate of the file into memory.</summary>
    public static X509Certificate2 LoadPem(string path)
    {
        var collection = new X509Certificate2Collection();
        collection.Import(File.ReadAllBytes(path));
        if (collection.Count == 0)
        {
            throw new InvalidOperationException($"No certificates found in '{path}'.");
        }

        return collection[0];
    }

    private void Run(params string[] opensslArguments)
    {
        var psi = new ProcessStartInfo("openssl")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = _directory,
        };
        foreach (var argument in opensslArguments)
        {
            psi.ArgumentList.Add(argument);
        }

        using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start openssl.");
        process.WaitForExit(TimeSpan.FromSeconds(30));
        var standardError = process.StandardError.ReadToEnd();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"openssl {string.Join(' ', opensslArguments)} failed ({process.ExitCode}): {standardError}");
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }
}

/// <summary>
/// MaxBot:CaCertificates:Path is bound as a single string or as a JSON array, and
/// Validate() fails fast when a configured bundle file is missing.
/// </summary>
public class CaCertificatesConfigurationTests : IDisposable
{
    private readonly List<string> _tempFiles = new();

    private string WriteFile(string content)
    {
        var path = Path.Combine(Path.GetTempPath(), $"maxbotkit-ca-test-{Guid.NewGuid():N}.pem");
        File.WriteAllText(path, content);
        _tempFiles.Add(path);
        return path;
    }

    public void Dispose()
    {
        foreach (var path in _tempFiles)
        {
            try
            {
                File.Delete(path);
            }
            catch
            {
                // Best effort cleanup.
            }
        }
    }

    [Fact]
    public void Path_as_single_string_is_bound_from_section()
    {
        var bundle = WriteFile("dummy bundle for binding test\n");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "token",
            ["MaxBot:CaCertificates:Path"] = bundle,
        }).Build();

        var services = new ServiceCollection().AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<MaxBotOptions>>().Value;

        Assert.True(options.CaCertificates.IsConfigured);
        Assert.Equal(new[] { bundle }, options.CaCertificates.Paths);
    }

    [Fact]
    public void Path_as_array_is_bound_from_section()
    {
        var bundle1 = WriteFile("dummy bundle 1\n");
        var bundle2 = WriteFile("dummy bundle 2\n");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "token",
            ["MaxBot:CaCertificates:Path:0"] = bundle1,
            ["MaxBot:CaCertificates:Path:1"] = bundle2,
        }).Build();

        var services = new ServiceCollection().AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<MaxBotOptions>>().Value;

        Assert.True(options.CaCertificates.IsConfigured);
        Assert.Equal(new[] { bundle1, bundle2 }, options.CaCertificates.Paths);
    }

    [Fact]
    public void Absent_section_keeps_ca_unconfigured()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "token",
        }).Build();

        var services = new ServiceCollection().AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<IOptions<MaxBotOptions>>().Value;

        Assert.False(options.CaCertificates.IsConfigured);
        Assert.Empty(options.CaCertificates.Paths);
    }

    [Fact]
    public void Missing_bundle_fails_validation_with_remediation()
    {
        var options = new MaxBotOptions
        {
            BotToken = "token",
            CaCertificates = new CaCertificatesOptions { Paths = new[] { "/nonexistent/maxbotkit-bundle.pem" } },
        };

        var ex = Assert.Throws<MaxBotConfigurationException>(() => options.Validate());
        Assert.Contains("MaxBot:CaCertificates:Path", ex.Message);
        Assert.Contains("/nonexistent/maxbotkit-bundle.pem", ex.Message);
    }

    [Fact]
    public void Default_options_have_no_ca_bundle()
    {
        var options = new MaxBotOptions { BotToken = "token" };

        Assert.False(options.CaCertificates.IsConfigured);
        options.Validate(); // must not throw on CA grounds
    }
}

/// <summary>
/// MaxBotHttpClientHandler: unconfigured options keep the stock handler; a configured
/// bundle switches the trust model to the bundle only (the system store contributes
/// no trust).
/// </summary>
public class CaCertificatesHandlerTests
{
    private static MaxBotOptions OptionsWithBundles(params string[] bundles) => new()
    {
        BotToken = "token",
        CaCertificates = new CaCertificatesOptions { Paths = bundles },
    };

    [Fact]
    public void Unconfigured_options_keep_stock_handler()
    {
        var options = new MaxBotOptions { BotToken = "token" };

        using var handler = MaxBotHttpClientHandler.Create(options);

        Assert.Null(handler.ServerCertificateCustomValidationCallback);
    }

    [Fact]
    public void Bundle_handler_trusts_chain_ending_in_bundle_root()
    {
        if (!TestPki.IsOpenSslAvailable())
        {
            return; // openssl CLI not available on this machine
        }

        using var pki = TestPki.Create();
        var rootPem = pki.NewRootCa("trusted", "MaxBotKit Trusted Root CA");
        var leafPem = pki.NewServerLeaf("leaf", rootPem, pki.FilePath("trusted.key"), "platform-api2.max.ru");
        using var leaf = TestPki.LoadPem(leafPem);

        var options = OptionsWithBundles(rootPem);
        options.Validate();

        using var handler = MaxBotHttpClientHandler.Create(options);
        var callback = handler.ServerCertificateCustomValidationCallback;
        Assert.NotNull(callback);

        Assert.True(callback!(null!, leaf, null!, SslPolicyErrors.None));
        // The platform layer flags the chain (its system store lacks the root);
        // the handler re-validates against the bundle and accepts it.
        Assert.True(callback!(null!, leaf, null!, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void Bundle_handler_rejects_leaf_from_root_not_in_bundle()
    {
        if (!TestPki.IsOpenSslAvailable())
        {
            return;
        }

        using var pki = TestPki.Create();
        var trustedRootPem = pki.NewRootCa("trusted", "MaxBotKit Trusted Root CA");
        var foreignRootPem = pki.NewRootCa("foreign", "MaxBotKit Foreign Root CA");
        var leafPem = pki.NewServerLeaf("leaf", foreignRootPem, pki.FilePath("foreign.key"), "platform-api2.max.ru");
        using var leaf = TestPki.LoadPem(leafPem);

        var options = OptionsWithBundles(trustedRootPem);

        using var handler = MaxBotHttpClientHandler.Create(options);
        var callback = handler.ServerCertificateCustomValidationCallback;
        Assert.NotNull(callback);

        Assert.False(callback!(null!, leaf, null!, SslPolicyErrors.None));
        Assert.False(callback!(null!, leaf, null!, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void Bundle_handler_rejects_policy_violations_and_missing_certificate()
    {
        if (!TestPki.IsOpenSslAvailable())
        {
            return;
        }

        using var pki = TestPki.Create();
        var rootPem = pki.NewRootCa("root", "MaxBotKit Policy Root CA");
        var leafPem = pki.NewServerLeaf("leaf", rootPem, pki.FilePath("root.key"), "platform-api2.max.ru");
        using var leaf = TestPki.LoadPem(leafPem);

        var options = OptionsWithBundles(rootPem);

        using var handler = MaxBotHttpClientHandler.Create(options);
        var callback = handler.ServerCertificateCustomValidationCallback;
        Assert.NotNull(callback);

        Assert.False(callback!(null!, leaf, null!, SslPolicyErrors.RemoteCertificateNameMismatch));
        Assert.False(callback!(null!, leaf, null!, SslPolicyErrors.RemoteCertificateNotAvailable));
        Assert.False(callback!(null!, null!, null!, SslPolicyErrors.None));
    }

    [Fact]
    public void Bundle_handler_assembles_chain_across_multiple_bundles()
    {
        if (!TestPki.IsOpenSslAvailable())
        {
            return;
        }

        // root <- intermediate <- leaf; the intermediate lives in one bundle,
        // the root in another (ExtraStore fills the gap, the root decides trust).
        using var pki = TestPki.Create();
        var rootPem = pki.NewRootCa("root", "MaxBotKit Multi Root CA");
        var intermediatePem = pki.NewIntermediateCa(
            "intermediate", rootPem, pki.FilePath("root.key"), "MaxBotKit Multi Intermediate CA");
        var leafPem = pki.NewServerLeaf(
            "leaf", intermediatePem, pki.FilePath("intermediate.key"), "platform-api2.max.ru");
        using var leaf = TestPki.LoadPem(leafPem);

        var options = OptionsWithBundles(intermediatePem, rootPem);

        using var handler = MaxBotHttpClientHandler.Create(options);
        var callback = handler.ServerCertificateCustomValidationCallback;
        Assert.NotNull(callback);

        Assert.True(callback!(null!, leaf, null!, SslPolicyErrors.None));
        Assert.True(callback!(null!, leaf, null!, SslPolicyErrors.RemoteCertificateChainErrors));
    }

    [Fact]
    public void Unparseable_bundle_fails_handler_creation()
    {
        var path = Path.Combine(Path.GetTempPath(), $"maxbotkit-ca-test-{Guid.NewGuid():N}.pem");
        File.WriteAllText(path, "this is not a certificate bundle\n");
        try
        {
            var options = OptionsWithBundles(path);

            var ex = Assert.Throws<MaxBotConfigurationException>(() => MaxBotHttpClientHandler.Create(options));
            Assert.Contains(path, ex.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Missing_bundle_fails_handler_creation()
    {
        var options = OptionsWithBundles("/nonexistent/maxbotkit-bundle.pem");

        Assert.Throws<MaxBotConfigurationException>(() => MaxBotHttpClientHandler.Create(options));
    }
}

/// <summary>
/// End-to-end: AddMaxBotKit pushes the configured bundle into the primary handler of
/// the named client (the handler is created on the first client creation).
/// </summary>
public class CaCertificatesDependencyInjectionTests
{
    [Fact]
    public void AddMaxBotKit_builds_bundle_handler_for_the_client()
    {
        if (!TestPki.IsOpenSslAvailable())
        {
            return;
        }

        using var pki = TestPki.Create();
        var rootPem = pki.NewRootCa("di", "MaxBotKit DI Root CA");

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "token",
            ["MaxBot:CaCertificates:Path"] = rootPem,
        }).Build();

        var services = new ServiceCollection()
            .AddLogging()
            .AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();

        // Resolving the client creates the named HttpClient, which builds the primary
        // handler from the configured bundle — it must succeed without a network call.
        var api = provider.GetRequiredService<IMaxBotApi>();

        Assert.IsType<MaxBotClient>(api);
    }

    [Fact]
    public void AddMaxBotKit_with_missing_bundle_fails_on_first_client_resolve()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["MaxBot:BotToken"] = "token",
            ["MaxBot:CaCertificates:Path"] = "/nonexistent/maxbotkit-bundle.pem",
        }).Build();

        var services = new ServiceCollection()
            .AddLogging()
            .AddMaxBotKit(configuration, useLongPolling: false);
        using var provider = services.BuildServiceProvider();

        // Proves the option really flows into handler construction: an unconfigured or
        // ignored CA section would let this resolve fine.
        Assert.Throws<MaxBotConfigurationException>(() => provider.GetRequiredService<IMaxBotApi>());
    }
}
