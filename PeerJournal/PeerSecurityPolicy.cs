using System.Security.Cryptography;
using System.Diagnostics;
using System.Text.Json;

namespace Neos.PeerJournal;

public sealed record PeerRoleRevocation(string Sid,string Device,long ThroughRoleEpoch,string[] AcceptedOperations);
public sealed record PeerSecurityDocument(string Domain,Guid Network,long Epoch,PeerRoleRevocation[] Revocations,DateTimeOffset Issued,DateTimeOffset Expires);

// Offline, independently signed snapshots for the synthetic trust domain. A cutover
// never trusts a peer's clock: only explicitly confirmed event IDs survive a revocation.
public sealed class PeerSecurityPolicy {
    public const string Domain="neos3-synthetic-peer-security-v1";
    private readonly byte[] itAnchor,securityAnchor;
    private readonly SignedPeerRole signature;
    private readonly Dictionary<(string Sid,string Device),PeerRoleRevocation> revocations;
    private readonly DateTimeOffset issued,expires;
    private readonly long opened=Stopwatch.GetTimestamp();
    private readonly TimeSpan runtimeAllowance;
    internal bool IsCurrent {
        get {
            var now=DateTimeOffset.UtcNow;
            return now>=issued&&now<expires&&Stopwatch.GetElapsedTime(opened)<runtimeAllowance;
        }
    }
    public Guid Network {get;}
    public long Epoch {get;}
    public string Tag {get;}

    private PeerSecurityPolicy(PeerSecurityDocument doc,SignedPeerRole signature,byte[] it,byte[] security){
        Network=doc.Network;Epoch=doc.Epoch;this.signature=signature;issued=doc.Issued;expires=doc.Expires;
        runtimeAllowance=expires-DateTimeOffset.UtcNow;
        itAnchor=it;securityAnchor=security;Tag=Protocol.Hash(signature.Payload);
        revocations=doc.Revocations.ToDictionary(r=>(r.Sid,r.Device));
    }
    public static PeerSecurityPolicy Verify(SignedPeerRole signed,byte[] it,byte[] security,Guid network)=>
        ReadManifest(signed,it,security,network,false);
    private static PeerSecurityPolicy ReadManifest(SignedPeerRole signed,byte[] it,byte[] security,Guid network,bool historical){
        try {
            if(it is null||security is null)throw PeerRoleSession.Denied();
            var a=it.ToArray();var b=security.ToArray();
            signed=PeerRoleSession.VerifySigned(signed,a,b,256*1024);
            var doc=JsonSerializer.Deserialize<PeerSecurityDocument>(signed.Payload,PeerRoleSession.Strict)
                ??throw PeerRoleSession.Denied();
            if(doc.Domain!=Domain||doc.Network!=network||network==Guid.Empty||doc.Epoch<1||
               doc.Revocations is not {Length:<=64}||doc.Expires<=doc.Issued||doc.Expires-doc.Issued>TimeSpan.FromDays(30))throw PeerRoleSession.Denied();
            HashSet<(string,string)> unique=[];
            foreach(var r in doc.Revocations){
                if(r is null||!PeerRoleSession.ValidSid(r.Sid)||!Protocol.IsHash(r.Device)||r.ThroughRoleEpoch<1||
                    r.AcceptedOperations is not {Length:<=512}||r.AcceptedOperations.Any(x=>!Protocol.IsHash(x))||
                    r.AcceptedOperations.Distinct(StringComparer.Ordinal).Count()!=r.AcceptedOperations.Length||
                    !unique.Add((r.Sid,r.Device)))throw PeerRoleSession.Denied();
            }
            var result=new PeerSecurityPolicy(doc,signed,a,b);
            if(!historical&&!result.IsCurrent)throw PeerRoleSession.Denied();
            return result;
        } catch(Exception e) when(e is CryptographicException or JsonException or ArgumentException) {
            throw PeerRoleSession.Denied();
        }
    }
    public static PeerSecurityPolicy SelectStartup(SignedPeerRole provisioned,SignedPeerRole? received,
        byte[] it,byte[] security,Guid network){
        var baseline=ReadManifest(provisioned,it,security,network,true);
        if(received is null){
            if(!baseline.IsCurrent)throw PeerRoleSession.Denied();
            return baseline;
        }
        var remote=ReadManifest(received,it,security,network,true);
        var selected=remote.Epoch>=baseline.Epoch?remote:baseline;
        var earlier=ReferenceEquals(selected,remote)?baseline:remote;
        if(!selected.IsCurrent||!selected.CanReplace(earlier))throw PeerRoleSession.Denied();
        return selected;
    }

    internal SignedPeerRole Export()=>new(signature.Payload.ToArray(),signature.ItSignature.ToArray(),signature.SecuritySignature.ToArray());
    internal PeerSecurityPolicy Propose(SignedPeerRole signed,string tag){
        var received=Verify(signed,itAnchor,securityAnchor,Network);
        if(received.Tag!=tag||received.Epoch<Epoch||received.Tag==Tag)throw PeerRoleSession.Denied();
        return received;
    }
    internal byte[] Save()=>JsonSerializer.SerializeToUtf8Bytes(signature);
    internal PeerSecurityPolicy ReadPrevious(byte[] prior){
        if(prior.Length>400*1024)throw PeerRoleSession.Denied();
        return ReadManifest(JsonSerializer.Deserialize<SignedPeerRole>(prior)??throw PeerRoleSession.Denied(),itAnchor,securityAnchor,Network,true);
    }
    internal bool CanReplace(PeerSecurityPolicy prior) {
        if(Epoch<prior.Epoch)return false;
        if(Epoch==prior.Epoch)return Tag==prior.Tag;
        foreach(var (subject,was) in prior.revocations){
            if(!revocations.TryGetValue(subject,out var next)||next.ThroughRoleEpoch<was.ThroughRoleEpoch||
               !next.AcceptedOperations.All(x=>was.AcceptedOperations.Contains(x,StringComparer.Ordinal)))return false;
        }
        return true;
    }
    internal PeerRoleSession ReadRole(ChangeSet body) {
        var proof=body.UserProof??throw PeerRoleSession.Denied();
        return PeerRoleSession.VerifyAt(proof.Role,itAnchor,securityAnchor,Network,body.Device,proof.Sid,1,proof.ClaimedAt);
    }
    public bool AllowsSession(PeerRoleSession role)=>role.Network==Network&&role.IsActive&&IsCurrent&&!IsRevoked(role);
    internal bool IsRevoked(PeerRoleSession role,string? operation=null)=>
        revocations.TryGetValue((role.Sid,role.Device),out var r)&&role.Epoch<=r.ThroughRoleEpoch&&
          (operation is null||!r.AcceptedOperations.Contains(operation,StringComparer.Ordinal));
}
