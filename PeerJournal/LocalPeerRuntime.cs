using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;

namespace Neos.PeerJournal;

// In-process loopback fixture for the approved-client lifecycle. Not a WPF or LAN integration.
public sealed class LocalPeerRuntime : IAsyncDisposable {
    public enum Contact { NotChecked, HorizonReached, Unreachable, TimedOut, Rejected, Incomplete }
    public sealed record Peer(string CertificatePin,int Port);
    public sealed record PeerResult(string CertificatePin,Contact Contact,long? Horizon);
    public sealed record Round(DateTimeOffset CompletedAt,Journal.Unsettled Unsettled,IReadOnlyList<PeerResult> Peers) {
        public bool AllConfiguredHorizonsReached => Peers.Count>0 && Unsettled.Pending==0 && Unsettled.Quarantined==0 && Peers.All(p=>p.Contact==Contact.HorizonReached);
    }
    private readonly TcpListener listener;
    private readonly Journal journal;
    private readonly X509Certificate2 certificate;
    private readonly Peer[] peers;
    private readonly string[] allowed;
    private readonly CancellationTokenSource lifetime=new();
    private readonly ConcurrentDictionary<string,LoopbackLink.PullCursor> cursors=new(StringComparer.Ordinal);
    private readonly TaskCompletionSource<Round> first=new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task returning, reception;
    private readonly FileStream lease;
    private readonly TimeSpan period;
    private readonly object shutdown=new();
    private Task? close;
    private Round? last;
    public Round? LastCompletedRound => Volatile.Read(ref last);
    public Task<Round> FirstRound => first.Task;
    public Task Completion => Task.WhenAll(returning,reception);

    public LocalPeerRuntime(int port,Journal journal,X509Certificate2 certificate,IEnumerable<Peer> registered,
        TimeSpan? period=null) {
        if (port is <1024 or >65535) throw new ArgumentOutOfRangeException(nameof(port));
        this.period=period??TimeSpan.FromSeconds(2);
        if (this.period<TimeSpan.FromMilliseconds(50)||this.period>TimeSpan.FromMinutes(1))
            throw new ArgumentOutOfRangeException(nameof(period));
        this.journal=journal;this.certificate=certificate;
        var self=LoopbackLink.Pin(certificate);
        var now=DateTime.UtcNow;
        if (!certificate.HasPrivateKey||now<certificate.NotBefore.ToUniversalTime()||now>certificate.NotAfter.ToUniversalTime())
            throw new AuthenticationException("Ungültiges lokales Testzertifikat.");
        peers=registered.Take(21).ToArray();
        if (peers.Length>20||peers.Any(p=>p.Port<1024||p.Port>65535||p.Port==port||
            !Protocol.IsHash(p.CertificatePin)||p.CertificatePin==self)||
            peers.Select(p=>p.CertificatePin).Distinct(StringComparer.Ordinal).Count()!=peers.Length||
            peers.Select(p=>p.Port).Distinct().Count()!=peers.Length)
            throw new ArgumentException("Ungültige Test-Peerliste.");
        allowed=peers.Select(p=>p.CertificatePin).ToArray();
        lease=new FileStream(journal.StoragePath+".peer.lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
        listener=new(IPAddress.Loopback,port);
        try { if (allowed.Length>0) listener.Start(16); }
        catch { lease.Dispose(); lifetime.Dispose(); throw; }
        reception=allowed.Length==0?Task.CompletedTask:Task.Run(ReceiveUntilClosed);
        returning=Task.Run(PullUntilClosed);
    }

    private async Task ReceiveUntilClosed() {
        while (!lifetime.IsCancellationRequested) {
            try {
                await LoopbackLink.ServeOneAsync(listener,journal,certificate,allowed,lifetime.Token).ConfigureAwait(false);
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
                using var slots=new SemaphoreSlim(4);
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

    private async Task<PeerResult> Assess(Peer peer,SemaphoreSlim slots,CancellationToken round) {
        try {await slots.WaitAsync(round).ConfigureAwait(false);}
        catch(OperationCanceledException) { return new(peer.CertificatePin,Contact.NotChecked,null); }
        long? horizon=null;
        try {
            var cursor=cursors.GetOrAdd(peer.CertificatePin,p=>new(p,0));
            for(int page=0;page<32;page++) {
                using var timeout=CancellationTokenSource.CreateLinkedTokenSource(round);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                var pull=await LoopbackLink.PullPageAsync(new IPEndPoint(IPAddress.Loopback,peer.Port),
                    journal,certificate,cursor,horizon,timeout.Token).ConfigureAwait(false);
                cursor=pull.Cursor;
                cursors[peer.CertificatePin]=cursor;
                horizon=pull.Horizon;
                if(pull.Complete) return new(peer.CertificatePin,Contact.HorizonReached,horizon);
            }
            return new(peer.CertificatePin,Contact.Incomplete,horizon);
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
