using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Neos;

namespace Neos.PeerJournal;

// Test-domain authorization only. The operator-provisioned minimum epoch is not
// a distributed rollback witness. It must not be used as evidence in production.
[Flags] public enum PeerPermission { Read=1,Create=2,Update=4,Delete=8 }
[Flags] public enum PeerSpecial { Aggregate=1,Audit=2,ResearchRows=4,AggregateExport=8 }
public sealed record PeerTableRule(string Table,PeerPermission Allowed);
public sealed record PeerRoleDocument(string Domain,Guid Network,string Device,string Sid,long Epoch,
    DateTimeOffset Issued,DateTimeOffset Expires,PeerTableRule[] Tables,PeerSpecial Special);
public sealed record SignedPeerRole(byte[] Payload,byte[] ItSignature,byte[] SecuritySignature);

public sealed class PeerRoleSession {
    public const string SyntheticDomain="neos3-synthetic-role-v1";
    internal static readonly JsonSerializerOptions Strict=new() {
        UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties=false,
        MaxDepth=8
    };
    private static readonly HashSet<string> Known=Model.Sheets.Select(s=>s.Table).ToHashSet(StringComparer.Ordinal);
    private const PeerPermission All=PeerPermission.Read|PeerPermission.Create|PeerPermission.Update|PeerPermission.Delete;
    private const PeerSpecial AllSpecial=PeerSpecial.Aggregate|PeerSpecial.Audit|PeerSpecial.ResearchRows|PeerSpecial.AggregateExport;
    internal static bool ValidSid(string? sid)=>sid is {Length:>0 and <=180} && Regex.IsMatch(sid,@"\AS-1-(?:0|[1-9][0-9]{0,14})(?:-(?:0|[1-9][0-9]{0,9})){1,15}\z");
    private readonly SignedPeerRole signed;
    internal long Epoch {get;}
    private readonly Dictionary<string,PeerPermission> tableRights;
    private readonly PeerSpecial special;
    private readonly DateTimeOffset issued,expires;
    private readonly long started=Stopwatch.GetTimestamp();
    private readonly TimeSpan duration;
    private int ended;
    public Guid Network {get;}
    public string Device {get;}
    public string Sid {get;}
    public bool IsActive {
        get {
            if(Volatile.Read(ref ended)!=0)return false;
            var now=DateTimeOffset.UtcNow;
            if(now>=issued&&now<expires&&Stopwatch.GetElapsedTime(started)<duration)return true;
            End();
            return false;
        }
    }

    private PeerRoleSession(PeerRoleDocument doc,Dictionary<string,PeerPermission> tableRights,DateTimeOffset now,SignedPeerRole signed){
        this.signed=signed;Epoch=doc.Epoch;this.tableRights=tableRights;special=doc.Special;
        Network=doc.Network;Device=doc.Device;Sid=doc.Sid;issued=doc.Issued;expires=doc.Expires;
        duration=doc.Expires-now;
    }

    public static PeerRoleSession Verify(SignedPeerRole signed,byte[] itAnchor,byte[] securityAnchor,Guid network,
        string device,string sid,long minimumEpoch) {
        return VerifyAt(signed,itAnchor,securityAnchor,network,device,sid,minimumEpoch,DateTimeOffset.UtcNow);
    }

    internal static PeerRoleSession VerifyAt(SignedPeerRole signed,byte[] itAnchor,byte[] securityAnchor,Guid network,
        string device,string sid,long minimumEpoch,DateTimeOffset now){
        try {
            if(network==Guid.Empty||!Protocol.IsHash(device)||minimumEpoch<1||!ValidSid(sid))throw Denied();
            signed=VerifySigned(signed,itAnchor,securityAnchor,16384);
            var doc=JsonSerializer.Deserialize<PeerRoleDocument>(signed.Payload,Strict)??throw Denied();
            if(doc.Domain!=SyntheticDomain||doc.Network!=network||doc.Device!=device||doc.Sid!=sid||doc.Epoch<minimumEpoch||
               doc.Issued>now||doc.Expires<=now||doc.Expires-doc.Issued>TimeSpan.FromDays(30)||
               doc.Tables is null||doc.Tables.Length>Known.Count||(doc.Special&~AllSpecial)!=0)throw Denied();
            Dictionary<string,PeerPermission> rules=new(StringComparer.Ordinal);
            foreach(var entry in doc.Tables)
                if(entry?.Table is not string table||!Known.Contains(table)||entry.Allowed==0||(entry.Allowed&~All)!=0||
                   !rules.TryAdd(table,entry.Allowed))throw Denied();
            if(rules.Count==0&&doc.Special==0)throw Denied();
            return new(doc,rules,now,signed);
        }catch(Exception e) when(e is CryptographicException or JsonException or ArgumentException) {
            throw Denied();
        }
    }

    internal static SignedPeerRole VerifySigned(SignedPeerRole signed,byte[] itAnchor,byte[] securityAnchor,int maximum){
        if(signed?.Payload is not {Length:>0}||signed.Payload.Length>maximum||
           signed.ItSignature is not {Length:64}||signed.SecuritySignature is not {Length:64}||
           itAnchor is not {Length:>0 and <=256}||securityAnchor is not {Length:>0 and <=256})throw Denied();
        signed=new(signed.Payload.ToArray(),signed.ItSignature.ToArray(),signed.SecuritySignature.ToArray());
        using var it=ECDsa.Create();using var security=ECDsa.Create();
        ReadKey(it,itAnchor);ReadKey(security,securityAnchor);
        if(Protocol.Identity(it)==Protocol.Identity(security)||
           !it.VerifyData(signed.Payload,signed.ItSignature,HashAlgorithmName.SHA256)||
           !security.VerifyData(signed.Payload,signed.SecuritySignature,HashAlgorithmName.SHA256))throw Denied();
        return signed;
    }

    internal PeerUserProof AuthorizeEvent(){
        DemandActive();
        return new(Sid,DateTimeOffset.UtcNow,new(signed.Payload.ToArray(),signed.ItSignature.ToArray(),signed.SecuritySignature.ToArray()));
    }
    internal bool Had(string table,PeerPermission actions)=>actions!=0&&
        tableRights.TryGetValue(table,out var granted)&&(granted&actions)==actions;

    private static void ReadKey(ECDsa target,byte[] anchor){
        target.ImportSubjectPublicKeyInfo(anchor,out int used);
        if(used!=anchor.Length||target.ExportParameters(false).Curve.Oid.Value!="1.2.840.10045.3.1.7")throw Denied();
    }
    public void End()=>Interlocked.Exchange(ref ended,1);
    public bool Has(string table,PeerPermission permissions)=>permissions!=0&&IsActive&&
        tableRights.TryGetValue(table,out var granted)&&(granted&permissions)==permissions;
    public bool Has(PeerSpecial permission)=>permission!=0&&IsActive&&(special&permission)==permission;
    internal void Demand(string table,PeerPermission permission){if(!Has(table,permission))throw Denied();}
    internal void Demand(PeerSpecial permission){if(!Has(permission))throw Denied();}
    internal void DemandActive(){if(!IsActive)throw Denied();}
    internal static UnauthorizedAccessException Denied()=>new("Diese Aktion ist für die aktuelle NEOS-Sitzung nicht freigegeben.");
}
