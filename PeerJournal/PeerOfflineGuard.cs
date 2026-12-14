namespace Neos.PeerJournal;

public sealed record PeerFreshnessReceipt(Guid Network,string Device,string PolicyTag,DateTimeOffset? VerifiedUtc,
    DateTimeOffset HighWaterUtc);

// Local-clock and monotonic checks for the protected candidate. Neither the
// database nor its archives carry this independent Windows-user receipt.
public sealed class PeerOfflineGuard {
    public static readonly TimeSpan Limit=TimeSpan.FromHours(72);
    private static readonly TimeSpan ClockTolerance=TimeSpan.FromMinutes(2);
    private static readonly TimeSpan SaveInterval=TimeSpan.FromMinutes(1);
    private readonly object gate=new();
    private readonly Guid network;
    private readonly string device,policyTag;
    private readonly TimeProvider clock;
    private readonly Action<PeerFreshnessReceipt> persist;
    private readonly long openedTick;
    private readonly DateTimeOffset openedWall;
    private DateTimeOffset highWater,lastSaved;
    private DateTimeOffset? verified;
    private bool blocked;
    public PeerOfflineGuard(Guid network,string device,string policyTag,TimeProvider clock,PeerFreshnessReceipt? previous,
        Action<PeerFreshnessReceipt> persist){
        if(network==Guid.Empty||!Protocol.IsHash(device)||!Protocol.IsHash(policyTag))throw PeerRoleSession.Denied();
        this.network=network;this.device=device;this.policyTag=policyTag;
        this.clock=clock;this.persist=persist;
        openedWall=clock.GetUtcNow();openedTick=clock.GetTimestamp();highWater=openedWall;
        if(previous is null)return;
        if(previous.Network!=network||previous.Device!=device||!Protocol.IsHash(previous.PolicyTag)||
           previous.VerifiedUtc>previous.HighWaterUtc||previous.HighWaterUtc-openedWall>ClockTolerance){
            blocked=true;return;
        }
        highWater=previous.HighWaterUtc>openedWall?previous.HighWaterUtc:openedWall;
        lastSaved=previous.HighWaterUtc;
        if(previous.PolicyTag==policyTag)verified=previous.VerifiedUtc;
    }
    private DateTimeOffset Now() {
        if(blocked)throw PeerRoleSession.Denied();
        var wall=clock.GetUtcNow();
        var elapsed=clock.GetElapsedTime(openedTick);
        var mono=openedWall+elapsed;
        if(elapsed<TimeSpan.Zero||(wall-mono).Duration()>ClockTolerance||highWater-wall>ClockTolerance){
            blocked=true;throw PeerRoleSession.Denied();
        }
        if(wall>highWater)highWater=wall;
        if(mono>highWater)highWater=mono;
        return highWater;
    }
    public void Observe(LocalPeerRuntime.Round? round){
        lock(gate){
            var now=Now();
            if(round is null||round.Unsettled.Pending!=0||round.Unsettled.Quarantined!=0||
               round.Peers.Any(p=>p.Contact==LocalPeerRuntime.Contact.NotChecked)||
               !round.Peers.Any(p=>p.Contact==LocalPeerRuntime.Contact.HorizonReached))return;
            DateTimeOffset at=round.CompletedAt;
            if(at>now||now-at>TimeSpan.FromSeconds(30)||at<=verified)return;
            bool needCheckpoint=!verified.HasValue||now-verified.Value>=Limit||now-lastSaved>=SaveInterval;
            verified=at;
            if(needCheckpoint)Save();
        }
    }
    public void Demand(){
        lock(gate){
            var now=Now();
            if(verified is not DateTimeOffset at||now-at>=Limit)throw PeerRoleSession.Denied();
        }
    }
    public void Checkpoint(){
        lock(gate){
            var now=Now();
            if(now-lastSaved>=SaveInterval)Save();
        }
    }
    private void Save(){
        try{
            persist(new(network,device,policyTag,verified,highWater));
            lastSaved=highWater;
        }catch{
            blocked=true;throw;
        }
    }
}
