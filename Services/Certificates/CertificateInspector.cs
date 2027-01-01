using System.Buffers.Binary;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;

namespace ActiveRoles.Dashboard.Services.Certificates;

/// <summary>How the endpoint presents its certificate.</summary>
public enum CertificateEndpointProtocol
{
    /// <summary>TLS from the first byte (HTTPS, LDAPS, SQL Server strict/TDS 8, ...).</summary>
    Tls,
    /// <summary>SQL Server: TLS handshake wrapped in TDS PRELOGIN packets.</summary>
    SqlServer
}

public enum CertificateStatus
{
    Ok,
    Expiring,
    Expired,
    NotYetValid,
    Error
}

public sealed record CertificateChainElement(string Subject, string Issuer, string Thumbprint, DateTime NotBeforeUtc, DateTime NotAfterUtc);

/// <summary>Result of inspecting the certificate an endpoint presents. Never contains private key material.</summary>
public sealed class CertificateInspectionResult
{
    public string Host { get; init; } = string.Empty;
    public int Port { get; init; }
    public CertificateEndpointProtocol Protocol { get; init; }
    public DateTime CheckedAtUtc { get; init; }
    public CertificateStatus Status { get; set; }
    public string? Error { get; set; }

    public string? Subject { get; set; }
    public string? Issuer { get; set; }
    public string? Thumbprint { get; set; }
    public string? SerialNumber { get; set; }
    public DateTime? NotBeforeUtc { get; set; }
    public DateTime? NotAfterUtc { get; set; }
    public int? DaysRemaining { get; set; }
    public List<string> SubjectAlternativeNames { get; set; } = new();
    public bool HostnameMatches { get; set; }
    public bool SelfSigned { get; set; }
    public string? TlsProtocol { get; set; }
    public List<string> ChainErrors { get; set; } = new();
    public List<CertificateChainElement> Chain { get; set; } = new();
}

/// <summary>
/// Read-only endpoint certificate collector: connects to an endpoint, captures the certificate and chain
/// the server presents during the TLS handshake, and classifies expiry. Validation is always accepted so
/// that invalid/expired certificates can be reported rather than aborting the connection.
/// </summary>
public sealed class CertificateInspector
{
    public const int DefaultWarningDays = 30;
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly TimeProvider _time;

    public CertificateInspector(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Classifies a validity window against the current time and the warning threshold.</summary>
    public static CertificateStatus Classify(DateTime notBeforeUtc, DateTime notAfterUtc, DateTime nowUtc, int warningDays)
    {
        if (nowUtc < notBeforeUtc) return CertificateStatus.NotYetValid;
        if (nowUtc >= notAfterUtc) return CertificateStatus.Expired;
        return notAfterUtc - nowUtc <= TimeSpan.FromDays(Math.Max(0, warningDays))
            ? CertificateStatus.Expiring
            : CertificateStatus.Ok;
    }

    /// <summary>Whole days until expiry (negative once expired).</summary>
    public static int DaysRemaining(DateTime notAfterUtc, DateTime nowUtc) =>
        (int)Math.Floor((notAfterUtc - nowUtc).TotalDays);

    public async Task<CertificateInspectionResult> InspectAsync(
        string host, int port, CertificateEndpointProtocol protocol, int warningDays = DefaultWarningDays,
        TimeSpan? timeout = null, CancellationToken ct = default)
    {
        var result = new CertificateInspectionResult
        {
            Host = host,
            Port = port,
            Protocol = protocol,
            CheckedAtUtc = _time.GetUtcNow().UtcDateTime
        };

        if (string.IsNullOrWhiteSpace(host) || port is < 1 or > 65535)
        {
            result.Status = CertificateStatus.Error;
            result.Error = "Invalid host or port.";
            return result;
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout ?? DefaultTimeout);

        X509Certificate2? leaf = null;
        SslPolicyErrors policyErrors = SslPolicyErrors.None;
        List<CertificateChainElement> chain = new();
        List<string> chainErrors = new();

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, cts.Token);
            Stream transport = client.GetStream();

            if (protocol == CertificateEndpointProtocol.SqlServer)
            {
                if (!await TdsPrelogin.NegotiateAsync(transport, cts.Token))
                {
                    result.Status = CertificateStatus.Error;
                    result.Error = "The SQL Server does not support encryption; no certificate is presented.";
                    return result;
                }
                transport = new TdsPreloginStream(transport);
            }

            await using var ssl = new SslStream(transport, leaveInnerStreamOpen: true, (_, cert, ch, errors) =>
            {
                policyErrors = errors;
                if (cert != null) leaf = new X509Certificate2(cert);
                if (ch != null)
                {
                    foreach (var el in ch.ChainElements)
                    {
                        var c = el.Certificate;
                        chain.Add(new CertificateChainElement(c.Subject, c.Issuer, c.Thumbprint, c.NotBefore.ToUniversalTime(), c.NotAfter.ToUniversalTime()));
                    }
                    foreach (var s in ch.ChainStatus)
                        if (s.Status != X509ChainStatusFlags.NoError)
                            chainErrors.Add(s.Status.ToString());
                }
                return true;
            });

            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = host,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
                EnabledSslProtocols = SslProtocols.None
            }, cts.Token);
            result.TlsProtocol = ssl.SslProtocol.ToString();
        }
        catch (Exception ex) when (leaf == null)
        {
            result.Status = CertificateStatus.Error;
            result.Error = $"{host}:{port} - " + (ex is OperationCanceledException && !ct.IsCancellationRequested ? "Connection timed out." : ex.Message);
            return result;
        }
        catch (Exception)
        {
            // Handshake failed after the certificate was captured (e.g. protocol mismatch); still report it.
        }

        using (leaf)
        {
            Populate(result, leaf!, warningDays);
        }
        result.Chain = chain;
        result.ChainErrors = chainErrors.Distinct().ToList();
        if (policyErrors.HasFlag(SslPolicyErrors.RemoteCertificateNameMismatch))
            result.HostnameMatches = false;
        return result;
    }

    private void Populate(CertificateInspectionResult result, X509Certificate2 cert, int warningDays)
    {
        var now = result.CheckedAtUtc;
        result.Subject = cert.Subject;
        result.Issuer = cert.Issuer;
        result.Thumbprint = cert.Thumbprint;
        result.SerialNumber = cert.SerialNumber;
        result.NotBeforeUtc = cert.NotBefore.ToUniversalTime();
        result.NotAfterUtc = cert.NotAfter.ToUniversalTime();
        result.DaysRemaining = DaysRemaining(result.NotAfterUtc.Value, now);
        result.Status = Classify(result.NotBeforeUtc.Value, result.NotAfterUtc.Value, now, warningDays);
        result.SelfSigned = string.Equals(cert.Subject, cert.Issuer, StringComparison.OrdinalIgnoreCase);
        result.HostnameMatches = cert.MatchesHostname(result.Host);

        var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().FirstOrDefault();
        if (san != null)
        {
            result.SubjectAlternativeNames.AddRange(san.EnumerateDnsNames().Select(n => "DNS:" + n));
            result.SubjectAlternativeNames.AddRange(san.EnumerateIPAddresses().Select(ip => "IP:" + ip));
        }
    }
}

/// <summary>Minimal TDS PRELOGIN exchange used to ask SQL Server to start a TLS handshake.</summary>
public static class TdsPrelogin
{
    public const byte PreloginPacketType = 0x12;
    private const byte EncryptOn = 0x01;
    private const byte EncryptNotSupported = 0x02;

    public static byte[] BuildRequest()
    {
        // Option table: VERSION (6 bytes), ENCRYPTION (1 byte), terminator.
        const int tableLength = 5 * 2 + 1;
        var payload = new byte[tableLength + 6 + 1];
        payload[0] = 0x00; BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(1), tableLength); BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(3), 6);
        payload[5] = 0x01; BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(6), tableLength + 6); BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(8), 1);
        payload[10] = 0xFF;
        payload[tableLength + 6] = EncryptOn;
        return Wrap(payload);
    }

    public static byte[] Wrap(ReadOnlySpan<byte> payload)
    {
        var packet = new byte[8 + payload.Length];
        packet[0] = PreloginPacketType;
        packet[1] = 0x01; // end of message
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)packet.Length);
        packet[6] = 0x01;
        payload.CopyTo(packet.AsSpan(8));
        return packet;
    }

    /// <summary>Returns the ENCRYPTION option value from a PRELOGIN response payload, or null when absent.</summary>
    public static byte? ReadEncryptionOption(ReadOnlySpan<byte> payload)
    {
        for (var i = 0; i + 5 <= payload.Length && payload[i] != 0xFF; i += 5)
        {
            if (payload[i] != 0x01) continue;
            int offset = BinaryPrimitives.ReadUInt16BigEndian(payload[(i + 1)..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(payload[(i + 3)..]);
            return length >= 1 && offset < payload.Length ? payload[offset] : null;
        }
        return null;
    }

    public static async Task<bool> NegotiateAsync(Stream stream, CancellationToken ct)
    {
        await stream.WriteAsync(BuildRequest(), ct);
        var header = new byte[8];
        await stream.ReadExactlyAsync(header, ct);
        int length = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2));
        if (length < 8) throw new InvalidDataException("Invalid TDS PRELOGIN response.");
        var payload = new byte[length - 8];
        await stream.ReadExactlyAsync(payload, ct);
        return ReadEncryptionOption(payload) is { } enc && enc != EncryptNotSupported;
    }
}

/// <summary>Wraps TLS handshake records in TDS PRELOGIN packets as SQL Server expects.</summary>
internal sealed class TdsPreloginStream : Stream
{
    private readonly Stream _inner;
    private int _remainingInPacket;

    public TdsPreloginStream(Stream inner) => _inner = inner;

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
    {
        while (_remainingInPacket == 0)
        {
            var header = new byte[8];
            await _inner.ReadExactlyAsync(header, ct);
            _remainingInPacket = BinaryPrimitives.ReadUInt16BigEndian(header.AsSpan(2)) - 8;
            if (_remainingInPacket < 0) throw new InvalidDataException("Invalid TDS packet.");
        }
        var read = await _inner.ReadAsync(buffer[..Math.Min(buffer.Length, _remainingInPacket)], ct);
        if (read == 0) return 0;
        _remainingInPacket -= read;
        return read;
    }

    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default) =>
        _inner.WriteAsync(TdsPrelogin.Wrap(buffer.Span), ct);

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct) =>
        WriteAsync(buffer.AsMemory(offset, count), ct).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
    public override void Write(byte[] buffer, int offset, int count) => WriteAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult();
    public override void Flush() => _inner.Flush();
    public override Task FlushAsync(CancellationToken ct) => _inner.FlushAsync(ct);

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
