using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Neos.PeerJournal;

// Application-owned runtime. No discovery, service, DNS, external relay or wildcard listener.
public sealed class LocalPeerRuntime : IAsyncDisposable {
    public enum Contact { NotChecked, HorizonReached, Unreachable, TimedOut, Rejected, Incomplete, PolicyUpdate }
    public sealed record Peer(string CertificatePin,int Port,string? Address=null);
    private sealed record RegisteredPeer(string CertificatePin,IPEndPoint Endpoint);
    public sealed record PeerResult(string CertificatePin,Contact Contact,long? Horizon);
    public sealed record Round(DateTimeOffset CompletedAt,Journal.Unsettled Unsettled,IReadOnlyList<PeerResult> Peers) {
        public bool AllConfiguredHorizonsReached => Peers.Count>0 && Unsettled.Pending==0 && Unsettled.Quarantined==0 && Peers.All(p=>p.Contact==Contact.HorizonReached);
    }
    private const int SessionSlots=4;
    private readonly TcpListener listener;
    private readonly Journal journal;
    private readonly X509Certificate2 certificate;
    private readonly RegisteredPeer[] peers;
    private readonly Dictionary<string,IPAddress> allowed;
    private readonly IPAddress bind;
    private readonly CancellationTokenSource lifetime=new();
    private readonly ConcurrentDictionary<string,LoopbackLink.PullCursor> cursors=new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<Round> first=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task returning, reception;
    private readonly SslStreamCertificateContext? serverContext;
    private readonly FileStream lease;
    private readonly TimeSpan period;
    private readonly object shutdown=new();
    private Task? close;
    private readonly Action<PeerSecurityUpdate>? stagePolicy;
    private int staged;
    public bool RequiresRestart=>Volatile.Read(ref staged)!=0;
    private Round? last;
    public Round? LastCompletedRound => Volatile.Read(ref last);
    public Task<Round> FirstRound => first.Task;
    public Task Completion => Task.WhenAll(returning,reception);

    public LocalPeerRuntime(int port,Journal journal,X509Certificate2 certificate,IEnumerable<Peer> registered,
        TimeSpan? period=null,string? bindAddress=null,Action<PeerSecurityUpdate>? stagePolicy=null) {
        if (port is <1024 or >65535) throw new ArgumentOutOfRangeException(nameof(port));
        this.period=period??TimeSpan.FromSeconds(2);
        if (this.period<TimeSpan.FromMilliseconds(50)||this.period>TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(period));
        this.journal=journal;this.certificate=certificate;this.stagePolicy=stagePolicy;
        var self=LoopbackLink.Pin(certificate);
        var now=DateTime.UtcNow;
        if (!certificate.HasPrivateKey||now<certificate.NotBefore.ToUniversalTime()||now>certificate.NotAfter.ToUniversalTime())
            throw new AuthenticationException("Ungültiges lokales Testzertifikat.");
        bind=bindAddress is null ? IPAddress.Loopback : PeerAddress.Parse(bindAddress);
        var entries=registered.Take(21).ToArray();
        if (entries.Length>20) throw new ArgumentException("Zu viele eingetragene Peers.");
        if (entries.Any(p=>p is null||p.Port is <1024 or >65535||!Protocol.IsHash(p.CertificatePin)||p.CertificatePin==self))
            throw new ArgumentException("Ungültige Peerliste.");
        peers=entries.Select(p=>{
            var address=p.Address is null && bindAddress is null ? IPAddress.Loopback :
                PeerAddress.Parse(p.Address??throw new ArgumentException("Die Gegenstelle benötigt eine exakte Adresse."));
            if (bindAddress is null && !address.Equals(IPAddress.Loopback) ||
                IPAddress.IsLoopback(address)!=IPAddress.IsLoopback(bind) || address.Equals(bind) && p.Port==port)
                throw new ArgumentException("Ungültige Gegenstelle für diese Bindung.");
            return new RegisteredPeer(p.CertificatePin,new IPEndPoint(address,p.Port));
        }).ToArray();
        if (peers.Select(p=>p.CertificatePin).Distinct(StringComparer.Ordinal).Count()!=peers.Length ||
            peers.Select(p=>p.Endpoint).Distinct().Count()!=peers.Length)
            throw new ArgumentException("Doppelter Fingerabdruck oder Endpunkt.");
        allowed=peers.ToDictionary(p=>p.CertificatePin,p=>p.Endpoint.Address,StringComparer.Ordinal);
        serverContext=allowed.Count==0?null:SslStreamCertificateContext.Create(certificate,null,offline:true);
        listener=new(bind,port) { ExclusiveAddressUse=true };
        lease=new FileStream(journal.StoragePath+".peer.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        try { if (allowed.Count>0) listener.Start(16); }
        catch { lease.Dispose(); lifetime.Dispose(); throw; }
        // Separate bounded sessions: an authorized-but-slow connection cannot monopolize Accept.
        reception=allowed.Count==0?Task.CompletedTask:
            Task.WhenAll(Enumerable.Range(0,SessionSlots).Select(_=>Task.Run(ReceiveUntilClosed)));
        returning=Task.Run(PullUntilClosed);
    }

    private async Task ReceiveUntilClosed() {
        while (!lifetime.IsCancellationRequested) {
            try {
                await LoopbackLink.ServeRegisteredAsync(listener,journal,certificate,allowed,serverContext!,lifetime.Token).ConfigureAwait(false);
            } catch (Exception e) when (lifetime.IsCancellationRequested &&
                e is OperationCanceledException or SocketException or ObjectDisposedException or InvalidOperationException) {
                return;
            } catch (Exception e) when (e is IOException or SocketException or AuthenticationException
                or OperationCanceledException or JsonException or CryptographicException or UnauthorizedAccessException) {
                // A failed fixture session closes; the next peer can still connect.
            }
        }
    }

    private async Task PullUntilClosed() {
        try {
            while (!lifetime.IsCancellationRequested) {
                using var budget=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                budget.CancelAfter(TimeSpan.FromSeconds(10));
                using var slots=new SemaphoreSlim(SessionSlots);
                var assessed=await Task.WhenAll(peers.Select(p=>Assess(p,slots,budget.Token))).ConfigureAwait(false);
                lifetime.Token.ThrowIfCancellationRequested();
                var report=new Round(DateTimeOffset.UtcNow,journal.CountUnsettled(),Array.AsReadOnly(assessed));
                Volatile.Write(ref last,report);
                first.TrySetResult(report);
                await Task.Delay(period,lifetime.Token).ConfigureAwait(false);
            }
        } catch(OperationCanceledException) when(lifetime.IsCancellationRequested) {
            first.TrySetCanceled(lifetime.Token);
        } catch(Exception e) {
            first.TrySetException(e);
            lifetime.Cancel();
            listener.Stop();
            throw;
        } finally {
            if(lifetime.IsCancellationRequested) first.TrySetCanceled(lifetime.Token);
        }
    }

    private async Task<PeerResult> Assess(RegisteredPeer peer,SemaphoreSlim slots,CancellationToken round) {
        try {await slots.WaitAsync(round).ConfigureAwait(false);}
        catch(OperationCanceledException) { return new(peer.CertificatePin,Contact.NotChecked,null); }
        long? horizon=null;
        try {
            var cursor=cursors.GetOrAdd(peer.CertificatePin,p=>new(p,0));
            for(int page=0;page<32;page++) {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(round);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                var pull=await LoopbackLink.PullRegisteredPageAsync(peer.Endpoint,bind,
                    journal,certificate,cursor,horizon,timeout.Token).ConfigureAwait(false);
                cursor=pull.Cursor;
                cursors[peer.CertificatePin]=cursor;
                horizon=pull.Horizon;
                if(pull.Complete) return new(peer.CertificatePin,Contact.HorizonReached,horizon);
            }
            return new(peer.CertificatePin,Contact.Incomplete,horizon);
        } catch(PeerSecurityUpdate update) {
            if(Interlocked.CompareExchange(ref staged,1,0)==0){
                lifetime.Cancel();listener.Stop();
                stagePolicy?.Invoke(update);
            }
            return new(peer.CertificatePin,Contact.PolicyUpdate,horizon);
        } catch(SocketException e) when(e.SocketErrorCode is SocketError.ConnectionRefused or SocketError.HostUnreachable) {
            return new(peer.CertificatePin,Contact.Unreachable,horizon);
        } catch(OperationCanceledException) {
            return new(peer.CertificatePin,Contact.TimedOut,horizon);
        } catch(Exception e) when(e is IOException or SocketException or AuthenticationException or
            JsonException or CryptographicException or UnauthorizedAccessException) {
            return new(peer.CertificatePin,Contact.Rejected,horizon);
        } finally {slots.Release();}
    }

    public ValueTask DisposeAsync() {
        lock(shutdown) return new(close??=CloseAsync());
    }
    private async Task CloseAsync() {
        lifetime.Cancel();
        listener.Stop();
        try {await Completion.ConfigureAwait(false);}
        finally {lease.Dispose(); lifetime.Dispose();}
    }
}
