using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Neos.PeerJournal;

// Test transport is intentionally locked to loopback. It is not a hospital-network service.
public static class LoopbackLink {
    private const int PageSize = 4;
    private const int MaxFrame = 400 * 1024;
    public sealed record PullCursor(string SourceCertificate, long Sequence, string? Anchor = null);
    private sealed record Query(int Version, Guid Network, long After, string? Anchor);
    private sealed record Reply(int Version, Guid Network, bool Restart, JournalPageItem[] Items);

    public static string Pin(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    // Caller owns the listener lifetime. No background service or external rendezvous.
    public static async Task ServeOneAsync(TcpListener listener, Journal local, X509Certificate2 certificate,
        IReadOnlyCollection<string> allowedDialers, CancellationToken cancellationToken) {
        EnsureLoopback((IPEndPoint)listener.LocalEndpoint);
        ValidateLocal(certificate);
        var allowed = allowedDialers.ToHashSet(StringComparer.Ordinal);
        if (allowed.Count == 0 || allowed.Any(pin => !Protocol.IsHash(pin))) throw new ArgumentException("Ungültige Zertifikatsliste.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        using var client = await listener.AcceptTcpClientAsync(token);
        using var tls = new SslStream(client.GetStream(), false, (_, remote, _, _) => IsAllowed(remote, allowed.Contains));
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
            ServerCertificate = certificate,
            ClientCertificateRequired = true,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, token);
        if (!IsAllowed(tls.RemoteCertificate, allowed.Contains)) throw new AuthenticationException("Gegenzertifikat nicht registriert.");
        var request = await ReadAsync<Query>(tls, token);
        if (request.Version != Protocol.Version || request.Network != local.Network || request.After < 0 || !ValidAnchor(request.After,request.Anchor))
            throw new InvalidDataException("Unpassender Synchronisationsauftrag.");
        bool restart = request.After > 0 && !local.IsReplayAnchor(request.After, request.Anchor!);
        await WriteAsync(tls, new Reply(Protocol.Version, local.Network, restart,
            local.Offer(restart ? 0 : request.After, PageSize).ToArray()), token);
    }

    public static async Task<PullCursor> PullOneAsync(IPEndPoint source, Journal local, X509Certificate2 certificate,
        PullCursor cursor, CancellationToken cancellationToken) {
        EnsureLoopback(source);
        ValidateLocal(certificate);
        if (!Protocol.IsHash(cursor.SourceCertificate) || cursor.Sequence < 0 || !ValidAnchor(cursor.Sequence,cursor.Anchor)) throw new ArgumentException("Ungültiger Übertragungsstand.");
        bool Match(string pin) => string.Equals(cursor.SourceCertificate, pin, StringComparison.Ordinal);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        using var client = new TcpClient(source.AddressFamily);
        await client.ConnectAsync(source, token);
        using var tls = new SslStream(client.GetStream(), false, (_, remote, _, _) => IsAllowed(remote, Match));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
            TargetHost = "localhost",
            ClientCertificates = new X509CertificateCollection { certificate },
            LocalCertificateSelectionCallback = (_, _, _, _, _) => certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, token);
        if (!IsAllowed(tls.RemoteCertificate, Match)) throw new AuthenticationException("Zielgerät nicht registriert.");
        await WriteAsync(tls, new Query(Protocol.Version, local.Network, cursor.Sequence, cursor.Anchor), token);
        var reply = await ReadAsync<Reply>(tls, token);
        if (reply.Version != Protocol.Version || reply.Network != local.Network || reply.Items is null || reply.Items.Length > PageSize)
            throw new InvalidDataException("Ungültige Antwort vom Testgerät.");
        long next = reply.Restart ? 0 : cursor.Sequence;
        string? anchor = reply.Restart ? null : cursor.Anchor;
        foreach (var item in reply.Items) {
            if (item is null || item.Sequence <= next || item.Change is null)
                throw new InvalidDataException("Ungültige Reihenfolge im Übertragungsfenster.");
            // Every entry is persisted before returning the new cursor. After interruption
            // the caller retains the prior cursor; idempotency makes the replay safe.
            anchor = local.Receive(item.Change).Operation;
            next = item.Sequence;
        }
        return cursor with { Sequence = next, Anchor = anchor };
    }

    private static bool IsAllowed(X509Certificate? remote, Func<string,bool> allow) {
        if (remote is null || !allow(Pin(remote))) return false;
        using var leaf = X509CertificateLoader.LoadCertificate(remote.GetRawCertData());
        var now = DateTime.UtcNow;
        return now >= leaf.NotBefore.ToUniversalTime() && now <= leaf.NotAfter.ToUniversalTime();
    }

    private static void ValidateLocal(X509Certificate2 certificate) {
        if (!certificate.HasPrivateKey || !IsAllowed(certificate, _ => true))
            throw new AuthenticationException("Ungültiges lokales Testzertifikat.");
    }

    private static bool ValidAnchor(long after, string? anchor) => after == 0 ? anchor is null : Protocol.IsHash(anchor);

    private static void EnsureLoopback(IPEndPoint endpoint) {
        if (!IPAddress.IsLoopback(endpoint.Address)) throw new ArgumentException("Testtransport akzeptiert nur Loopback.");
    }

    private static async Task<T> ReadAsync<T>(Stream stream, CancellationToken token) {
        var prefix = new byte[4];
        await stream.ReadExactlyAsync(prefix, token);
        int size = BinaryPrimitives.ReadInt32BigEndian(prefix);
        if (size is < 1 or > MaxFrame) throw new InvalidDataException("Ungültige Länge des Testpakets.");
        var bytes = new byte[size];
        await stream.ReadExactlyAsync(bytes, token);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException("Testpaket fehlt.");
    }

    private static async Task WriteAsync<T>(Stream stream, T payload, CancellationToken token) {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        if (bytes.Length is < 1 or > MaxFrame) throw new InvalidDataException("Testpaket überschreitet das Limit.");
        var prefix = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(prefix, bytes.Length);
        await stream.WriteAsync(prefix, token);
        await stream.WriteAsync(bytes, token);
        await stream.FlushAsync(token);
    }
}
