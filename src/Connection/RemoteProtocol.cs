using System.Buffers.Binary;
using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Director;

internal record RemotePacket(string Kind, string Text = "", string Session = "", int Id = 0, int Grant = 0);

// Session certificates persist only if the host issues a reusable invitation.
// Pin the certificate before sending any invitation credentials to the network.
internal static class RemoteProtocol
{
    internal const int DefaultPort = 42788, MaxRequest = 48 * 1024, MaxFrame = 32 * 1024 * 1024;
    internal const string Version = "Director/1";
    internal static X509Certificate2 CreateCertificate()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=DCS Director", key, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        using var cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(10));
        var pfx=cert.Export(X509ContentType.Pfx);
        try { return LoadCertificate(pfx); }
        finally { CryptographicOperations.ZeroMemory(pfx); }
    }

    internal static X509Certificate2 LoadCertificate(ReadOnlySpan<byte> pfx)
    {
        // Schannel requires a key container. No certificate is added to a trust store.
        return X509CertificateLoader.LoadPkcs12(pfx, default, X509KeyStorageFlags.UserKeySet | X509KeyStorageFlags.Exportable);
    }

    internal static async Task<SslStream> Authenticate(TcpClient tcp, IPAddress ip, int port,
        string invite, string name, CancellationToken token, Action? connected=null)
    {
        byte[] code;
        try { code = Convert.FromBase64String(invite.Trim()); }
        catch (FormatException) { throw new IOException(Ui.T("邀请码格式不正确")); }
        if (code.Length != 56) throw new IOException(Ui.T("邀请码格式不正确"));
        await tcp.ConnectAsync(ip, port, token).ConfigureAwait(false);
        connected?.Invoke();
        tcp.NoDelay = true;
        byte[] fingerprint = code[..32];
        var tls = new SslStream(tcp.GetStream(), false, (_, cert, _, _) =>
            cert != null && CryptographicOperations.FixedTimeEquals(fingerprint,cert.GetCertHash(HashAlgorithmName.SHA256)));
        try
        {
            await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
            {
                TargetHost = ip.ToString(), AllowTlsResume = false, AllowRenegotiation = false
            }, token).ConfigureAwait(false);
            await tls.WriteAsync(Encode(new(Version, name, Convert.ToBase64String(code,32,24)), false), token).ConfigureAwait(false);
            return tls;
        }
        catch { tls.Dispose(); throw; }
        finally { CryptographicOperations.ZeroMemory(code); }
    }

    // Network byte order: payload size, uncompressed size (0 for plain JSON).
    // Only the host can send compressed data. Commands have a much lower limit.
    internal static byte[] Encode(RemotePacket message, bool compress = true)
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(message);
        if (json.Length > MaxFrame) throw new InvalidDataException(Ui.T("远程数据超出大小限制"));
        int original = 0, length = json.Length;
        var data = new byte[length + 8];
        if (compress && length > 1024 && BrotliEncoder.TryCompress(json, data.AsSpan(8), out int packed, quality:1, window:20))
        {
            original = length;
            length = packed;
            Array.Resize(ref data, length + 8);
        }
        else json.CopyTo(data, 8);
        BinaryPrimitives.WriteInt32BigEndian(data, length);
        BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(4), original);
        return data;
    }

    internal static async Task<RemotePacket> Read(Stream source, int limit, CancellationToken token)
    {
        byte[] header = new byte[8];
        await source.ReadExactlyAsync(header, token).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        int original = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(4));
        if (length < 1 || length > limit || original < 0 || original > limit || (limit != MaxFrame && original != 0))
            throw new InvalidDataException(Ui.T("远程数据超出大小限制"));
        byte[] data = new byte[length];
        await source.ReadExactlyAsync(data, token).ConfigureAwait(false);
        if (original != 0)
        {
            var json = new byte[original];
            if (!BrotliDecoder.TryDecompress(data, json, out int written) || written != original)
                throw new InvalidDataException();
            data = json;
        }
        var packet = JsonSerializer.Deserialize<RemotePacket>(data);
        if (packet?.Kind == null || packet.Text == null || packet.Session == null) throw new InvalidDataException();
        return packet;
    }
}
