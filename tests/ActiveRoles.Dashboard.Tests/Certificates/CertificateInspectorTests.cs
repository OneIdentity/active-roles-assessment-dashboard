using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using ActiveRoles.Dashboard.Core;
using ActiveRoles.Dashboard.Models;
using ActiveRoles.Dashboard.Services;
using ActiveRoles.Dashboard.Services.Certificates;

namespace ActiveRoles.Dashboard.Tests.Certificates;

[Trait("Stage", "Certificates")]
public class CertificateInspectorTests
{
    private static readonly DateTime Now = new(2025, 6, 1, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(-10, 100, 30, CertificateStatus.Ok)]
    [InlineData(-10, 30, 30, CertificateStatus.Expiring)]
    [InlineData(-10, 5, 30, CertificateStatus.Expiring)]
    [InlineData(-10, 0, 30, CertificateStatus.Expired)]
    [InlineData(-10, -1, 30, CertificateStatus.Expired)]
    [InlineData(1, 100, 30, CertificateStatus.NotYetValid)]
    [InlineData(-10, 5, 0, CertificateStatus.Ok)]
    public void Classify_uses_validity_window_and_threshold(int notBeforeDays, int notAfterDays, int warnDays, CertificateStatus expected)
    {
        Assert.Equal(expected, CertificateInspector.Classify(Now.AddDays(notBeforeDays), Now.AddDays(notAfterDays), Now, warnDays));
    }

    [Fact]
    public void DaysRemaining_is_negative_once_expired()
    {
        Assert.Equal(10, CertificateInspector.DaysRemaining(Now.AddDays(10).AddHours(1), Now));
        Assert.Equal(-2, CertificateInspector.DaysRemaining(Now.AddDays(-1.5), Now));
    }

    [Fact]
    public void Prelogin_request_asks_for_encryption()
    {
        var packet = TdsPrelogin.BuildRequest();
        Assert.Equal(TdsPrelogin.PreloginPacketType, packet[0]);
        Assert.Equal(packet.Length, (packet[2] << 8) | packet[3]);
        Assert.Equal((byte)0x01, TdsPrelogin.ReadEncryptionOption(packet.AsSpan(8)));
    }

    [Theory]
    [InlineData(0x00)]
    [InlineData(0x01)]
    [InlineData(0x02)]
    [InlineData(0x03)]
    public void ReadEncryptionOption_returns_server_value(byte value)
    {
        byte[] payload = [0x00, 0x00, 0x0B, 0x00, 0x06, 0x01, 0x00, 0x11, 0x00, 0x01, 0xFF, 0, 0, 0, 0, 0, 0, value];
        Assert.Equal(value, TdsPrelogin.ReadEncryptionOption(payload));
    }

    [Fact]
    public void ReadEncryptionOption_absent_returns_null()
    {
        Assert.Null(TdsPrelogin.ReadEncryptionOption([0xFF]));
    }

    [Fact]
    public async Task InspectAsync_reports_self_signed_expiring_certificate()
    {
        using var cert = CreateCertificate("localhost", DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(10));
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            await using var ssl = new SslStream(client.GetStream());
            try { await ssl.AuthenticateAsServerAsync(cert); } catch { }
        });

        try
        {
            var result = await new CertificateInspector().InspectAsync("localhost", port, CertificateEndpointProtocol.Tls, 30);

            Assert.Equal(CertificateStatus.Expiring, result.Status);
            Assert.Null(result.Error);
            Assert.Equal(cert.Thumbprint, result.Thumbprint);
            Assert.True(result.SelfSigned);
            Assert.True(result.HostnameMatches);
            Assert.Contains("DNS:localhost", result.SubjectAlternativeNames);
            Assert.InRange(result.DaysRemaining!.Value, 9, 10);
        }
        finally
        {
            await server.WaitAsync(TimeSpan.FromSeconds(10));
            listener.Stop();
        }
    }

    [Fact]
    public async Task InspectAsync_unreachable_endpoint_returns_error()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        var result = await new CertificateInspector().InspectAsync("127.0.0.1", port, CertificateEndpointProtocol.Tls, timeout: TimeSpan.FromSeconds(5));

        Assert.Equal(CertificateStatus.Error, result.Status);
        Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task InspectAsync_invalid_port_returns_error()
    {
        var result = await new CertificateInspector().InspectAsync("localhost", 0, CertificateEndpointProtocol.Tls);
        Assert.Equal(CertificateStatus.Error, result.Status);
    }

    [Fact]
    public void Tool_is_registered_and_gated()
    {
        var none = new HashSet<DashboardPermission>();
        var granted = new HashSet<DashboardPermission> { DashboardPermission.UseCertificateInspector };

        Assert.Contains(ToolCatalog.All, t => t.Key == "certificateinspector");
        Assert.Contains(DashboardPermission.UseCertificateInspector, RolePermissionRegistry.ToolPermissions);
        Assert.True(RolePermissionRegistry.CanViewTools(granted, false));
        Assert.Contains(ToolCatalog.Available(granted, false), t => t.Key == "certificateinspector");
        Assert.DoesNotContain(ToolCatalog.Available(none, false), t => t.Key == "certificateinspector");
        Assert.True(RolePermissionRegistry.GetDefaultPermissions(DashboardRole.Auditor).Contains(DashboardPermission.UseCertificateInspector));
        Assert.False(RolePermissionRegistry.GetDefaultPermissions(DashboardRole.PowerUser).Contains(DashboardPermission.UseCertificateInspector));
    }

    private static X509Certificate2 CreateCertificate(string dnsName, DateTimeOffset notBefore, DateTimeOffset notAfter)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest($"CN={dnsName}", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddDnsName(dnsName);
        request.CertificateExtensions.Add(san.Build());
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        using var created = request.CreateSelfSigned(notBefore, notAfter);
        // Re-import so SChannel can use the private key on Windows.
        return X509CertificateLoader.LoadPkcs12(created.Export(X509ContentType.Pfx), null);
    }
}
