using System.Buffers.Binary;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Neos.PeerJournal;

// Public fixture methods remain loopback-only; addressed sessions are internal to the enrolled runtime.
public sealed class PeerSecurityUpdate(SignedPeerRole manifest,long epoch,bool conflict):IOException(
    conflict?"Abweichende signierte Sicherheitsrichtlinien.": "Neuere signierte Sicherheitsrichtlinie; Neustart erforderlich.") {
    public SignedPeerRole Manifest {get;}=manifest;
    public long Epoch {get;}=epoch;
    public bool Conflict {get;}=conflict;
}
public static class LoopbackLink {
    private const int PageSize = Protocol.ReceivePageSize;
    private const int MaxFrame = 400 * 1024;
    public sealed record PullCursor(string SourceCertificate, long Sequence, string? Anchor = null,string? Prefix = null);
    private sealed record Query(int Version, Guid Network, long After, string? Anchor, string? Prefix,long? Horizon,string? SecurityTag=null);
    private sealed record Reply(int Version, Guid Network, long Horizon, bool Restart, bool Complete, string? Prefix,JournalPageItem[] Items,string? SecurityTag=null,SignedPeerRole? PolicyNotice=null);
    public sealed record PullPage(PullCursor Cursor,long Horizon,bool Complete,bool Restarted);

    public static string Pin(X509Certificate certificate) => Convert.ToHexString(SHA256.HashData(certificate.GetRawCertData()));

    // Caller owns the listener lifetime. No background service or external rendezvous.
    public static Task ServeOneAsync(TcpListener listener, Journal local, X509Certificate2 certificate,
        IReadOnlyCollection<string> allowedDialers, CancellationToken cancellationToken) {
        EnsureLoopback((IPEndPoint)listener.LocalEndpoint);
        var allowed = allowedDialers.ToHashSet(StringComparer.Ordinal);
        if (allowed.Count == 0 || allowed.Any(pin => !Protocol.IsHash(pin))) throw new ArgumentException("Ungültige Zertifikatsliste.");
        return ServeCoreAsync(listener,local,certificate,IPAddress.IsLoopback,(_,pin)=>allowed.Contains(pin),cancellationToken);
    }

    internal static Task ServeRegisteredAsync(TcpListener listener,Journal local,X509Certificate2 certificate,
        IReadOnlyDictionary<string,IPAddress> allowed,SslStreamCertificateContext serverContext,CancellationToken cancellationToken) =>
        ServeCoreAsync(listener,local,certificate,address=>allowed.Values.Contains(address),
            (address,pin)=>allowed.TryGetValue(pin,out var expected)&&expected.Equals(address),cancellationToken,serverContext);

    private static async Task ServeCoreAsync(TcpListener listener,Journal local,X509Certificate2 certificate,
        Func<IPAddress,bool> addressAllowed,Func<IPAddress,string,bool> peerAllowed,CancellationToken cancellationToken, SslStreamCertificateContext? serverContext=null) {
        ValidateLocal(certificate);
        using var client = await listener.AcceptTcpClientAsync(cancellationToken);
        if (client.Client.RemoteEndPoint is not IPEndPoint remoteEndpoint || !addressAllowed(remoteEndpoint.Address))
            throw new AuthenticationException("Quelladresse nicht eingetragen.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        bool Match(string pin)=>peerAllowed(remoteEndpoint.Address,pin);
        using var tls = new SslStream(client.GetStream(), false, (_, remote, _, _) => IsAllowed(remote, Match));
        await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions {
            ServerCertificateContext = serverContext??SslStreamCertificateContext.Create(certificate,null,offline:true),
            ClientCertificateRequired = true,
            CertificateChainPolicy = PinnedLeafPolicy(),
            AllowTlsResume = false,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, token);
        if (!IsAllowed(tls.RemoteCertificate, Match)) throw new AuthenticationException("Gegenzertifikat nicht registriert.");
        var request = await ReadAsync<Query>(tls, token);
        if (request.Version != Protocol.Version || request.Network != local.Network || request.After < 0 ||
            request.Horizon < request.After || !ValidAnchor(request.After,request.Anchor,request.Prefix))
            throw new InvalidDataException("Unpassender Synchronisationsauftrag.");
        if(request.SecurityTag!=local.SecurityTag){
            if(!Protocol.IsHash(request.SecurityTag)||local.SecurityTag is not string tag)
                throw new InvalidDataException("Sicherheitsdomänen sind nicht kompatibel.");
            // Only provisioned mTLS devices reach this branch; never include fachliche data here.
            var manifest=local.ExportPolicy();
            await WriteAsync(tls,new Reply(Protocol.Version,local.Network,0,false,false,null,[],tag,manifest),token);
            return;
        }
        var window = local.Window(request.After,request.Anchor,request.Prefix,request.Horizon,PageSize);
        await WriteAsync(tls, new Reply(Protocol.Version,local.Network,window.Horizon,window.Restart,window.Complete,window.Prefix,window.Items,local.SecurityTag), token);
    }

    public static async Task<PullCursor> PullOneAsync(IPEndPoint source, Journal local, X509Certificate2 certificate,
        PullCursor cursor, CancellationToken cancellationToken) =>
        (await PullPageAsync(source,local,certificate,cursor,null,cancellationToken)).Cursor;

    public static Task<PullPage> PullPageAsync(IPEndPoint source, Journal local, X509Certificate2 certificate,
        PullCursor cursor,long? horizon,CancellationToken cancellationToken) {
        EnsureLoopback(source);
        return PullCoreAsync(source,null,local,certificate,cursor,horizon,cancellationToken);
    }

    internal static Task<PullPage> PullRegisteredPageAsync(IPEndPoint source,IPAddress bind,Journal local,X509Certificate2 certificate,
        PullCursor cursor,long? horizon,CancellationToken cancellationToken) =>
        PullCoreAsync(source,bind,local,certificate,cursor,horizon,cancellationToken);

    private static async Task<PullPage> PullCoreAsync(IPEndPoint source,IPAddress? bind,Journal local,X509Certificate2 certificate,
        PullCursor cursor,long? horizon,CancellationToken cancellationToken) {
        ValidateLocal(certificate);
        if (!Protocol.IsHash(cursor.SourceCertificate) || cursor.Sequence < 0 || horizon < cursor.Sequence || !ValidAnchor(cursor.Sequence,cursor.Anchor,cursor.Prefix)) throw new ArgumentException("Ungültiger Übertragungsstand.");
        bool Match(string pin) => string.Equals(cursor.SourceCertificate, pin, StringComparison.Ordinal);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(TimeSpan.FromSeconds(15));
        var token = limit.Token;
        using var client = new TcpClient(source.AddressFamily);
        if(bind is not null) client.Client.Bind(new IPEndPoint(bind,0));
        await client.ConnectAsync(source, token);
        using var tls = new SslStream(client.GetStream(), false, (_, remote, _, _) => IsAllowed(remote, Match));
        await tls.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
            TargetHost = source.Address.ToString(),
            CertificateChainPolicy = PinnedLeafPolicy(),
            AllowTlsResume = false,
            ClientCertificates = new X509CertificateCollection { certificate },
            LocalCertificateSelectionCallback = (_, _, _, _, _) => certificate,
            EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13
        }, token);
        if (!IsAllowed(tls.RemoteCertificate, Match)) throw new AuthenticationException("Zielgerät nicht registriert.");
        await WriteAsync(tls, new Query(Protocol.Version, local.Network, cursor.Sequence, cursor.Anchor,cursor.Prefix,horizon,local.SecurityTag), token);
        var reply = await ReadAsync<Reply>(tls, token);
        if(reply.Version!=Protocol.Version||reply.Network!=local.Network)throw new InvalidDataException("Falsche Sicherheitsdomäne.");
        if(reply.PolicyNotice is SignedPeerRole notice){
            if(reply.Items is not {Length:0}||reply.Horizon!=0||reply.Restart||reply.Complete||reply.Prefix is not null||
               !Protocol.IsHash(reply.SecurityTag)||reply.SecurityTag==local.SecurityTag)
                throw new InvalidDataException("Richtlinienmeldung enthält unzulässige Felder.");
            throw local.AcceptPolicyNotice(notice,reply.SecurityTag!);
        }
        if (reply.SecurityTag!=local.SecurityTag||reply.Horizon < 0 ||
            (!reply.Restart && (reply.Horizon < cursor.Sequence || horizon.HasValue && horizon != reply.Horizon)) ||
            reply.Items is null || reply.Items.Length > PageSize || !reply.Complete && reply.Items.Length != PageSize)
            throw new InvalidDataException("Ungültige Antwort vom Testgerät.");
        long next = reply.Restart ? 0 : cursor.Sequence;
        string? anchor = reply.Restart ? null : cursor.Anchor;
        foreach (var item in reply.Items) {
            if (item is null || item.Sequence <= next || item.Sequence > reply.Horizon ||
                item.Change?.Body is not {Length:>0 and <=Protocol.MaxBody})
                throw new InvalidDataException("Ungültige Reihenfolge im Übertragungsfenster.");
            anchor=Protocol.Hash(item.Change.Body);
            next=item.Sequence;
        }
        if (!ValidAnchor(next,anchor,reply.Prefix) || !reply.Restart && reply.Items.Length==0 &&
            !string.Equals(cursor.Prefix,reply.Prefix,StringComparison.Ordinal))
            throw new InvalidDataException("Ungültiger Prüfnachweis für die Übertragungsposition.");
        // Page-level durability: invalid envelopes do not leave partial imports.
        // On interruption the caller retains its prior cursor and replays idempotently.
        if(reply.Items.Length>0)local.ReceivePage(reply.Items.Select(item=>item.Change).ToArray(),token);
        return new(cursor with { Sequence = next, Anchor = anchor, Prefix=reply.Prefix },reply.Horizon,reply.Complete,reply.Restart);
    }

    private static X509ChainPolicy PinnedLeafPolicy()=>new() {
        DisableCertificateDownloads=true,
        RevocationMode=X509RevocationMode.NoCheck
    };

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

    private static bool ValidAnchor(long after,string? anchor,string? prefix) => after==0 ? anchor is null&&prefix is null : Protocol.IsHash(anchor)&&Protocol.IsHash(prefix);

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
