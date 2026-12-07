using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using WireMock.Server;
using WireMock.Settings;

namespace Vaga.Lumi.IntegrationTests.Rebase;

/// <summary>
/// A stub of the Rebase API served over HTTPS, with a certificate the test generates and the
/// client then pins.
/// </summary>
/// <remarks>
/// <para>
/// HTTPS because the client's settings refuse anything else: the token travels in an
/// <c>Authorization</c> header on every call, so a plain-HTTP base address would put it on the wire
/// in clear text. Tests that build the client by hand sidestep that rule by handing it an
/// <see cref="HttpClient"/> with a base address of its own; one that goes through the real
/// registration cannot, and should not.
/// </para>
/// <para>
/// The certificate is created here, exported to a temporary file for the server to load, and
/// accepted by the client only if the certificate it is presented hashes to the same bytes.
/// Pinning one certificate is a real check, which matters: a callback that returned
/// <c>true</c> for anything would be the one habit in this file worth copying into production by
/// mistake. It also means the stub's host name does not have to match.
/// </para>
/// <para>
/// Starting a TLS listener and generating a key costs a few seconds, so this is a class fixture:
/// one server for the whole class, with its mappings and its log reset between tests.
/// </para>
/// </remarks>
public sealed class RebaseHttpsStub : IDisposable
{
    private readonly DirectoryInfo _directory;
    private readonly byte[] _fingerprint;

    public RebaseHttpsStub()
    {
        _directory = Directory.CreateDirectory(Path.Join(
            Path.GetTempPath(),
            "vaga-lumi-tests",
            Guid.NewGuid().ToString("n")));

        // Random, so no password literal sits in a public repository for a scanner to find and a
        // reader to wonder about. The file it protects lives for the length of one test class.
        var password = Guid.NewGuid().ToString("n");
        var path = Path.Join(_directory.FullName, "stub.pfx");

        using var certificate = CreateCertificate();

        _fingerprint = certificate.GetCertHash(HashAlgorithmName.SHA256);

        File.WriteAllBytes(path, certificate.Export(X509ContentType.Pfx, password));

        Server = WireMockServer.Start(new WireMockServerSettings
        {
            UseSSL = true,
            CertificateSettings = new WireMockCertificateSettings
            {
                X509CertificateFilePath = path,
                X509CertificatePassword = password,
            },
        });
    }

    public WireMockServer Server { get; }

    /// <summary>
    /// The stub's root, with the trailing slash a relative request URI needs to resolve under it.
    /// </summary>
    public string BaseAddress => $"{Server.Url}/api/v1/";

    /// <summary>
    /// A real socket handler that trusts this stub's certificate and nothing else. Stands in for
    /// the innermost handler only, which leaves the registered chain — resilience pipeline and
    /// shared call budget — in place above it.
    /// </summary>
    public SocketsHttpHandler CreateHandler()
    {
        var fingerprint = _fingerprint;
        var handler = new SocketsHttpHandler();

        handler.SslOptions.RemoteCertificateValidationCallback =
            (_, presented, _, _) => presented is not null
                && CryptographicOperations.FixedTimeEquals(
                    presented.GetCertHash(HashAlgorithmName.SHA256),
                    fingerprint);

        return handler;
    }

    /// <summary>Forgets every mapping and every logged request, between tests.</summary>
    public void Reset()
    {
        Server.Reset();
        Server.ResetLogEntries();
    }

    public void Dispose()
    {
        Server.Stop();
        Server.Dispose();
        _directory.Delete(recursive: true);
    }

    private static X509Certificate2 CreateCertificate()
    {
        using var key = RSA.Create(2048);

        var request = new CertificateRequest(
            "CN=rebase-stub",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);

        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        request.CertificateExtensions.Add(names.Build());

        var now = DateTimeOffset.UtcNow;

        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddHours(1));
    }
}
