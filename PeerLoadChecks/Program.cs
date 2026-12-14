using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Neos.PeerJournal;

// Intentionally restricted to distinct synthetic SQLite journals and loopback.
// This is not a hospital reference load or a physical multi-host soak test.
if(args.Length!=1||!int.TryParse(args[0],NumberStyles.None,CultureInfo.InvariantCulture,out int seconds)||seconds is <10 or >1800)
    throw new ArgumentException("Expected duration in seconds (10–1800). Synthetic local test only.");
const int nodes=20,writers=10,rate=5;
string root=Path.Combine(Path.GetTempPath(),"neos3-peer-load-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
var network=Guid.NewGuid();
var ports=AllocatePorts(nodes);
var device=new ECDsa[nodes];
var tls=new X509Certificate2[nodes];
var journal=new Journal[nodes];
var runtime=new LocalPeerRuntime?[nodes];
var expected=new ConcurrentDictionary<Guid,string>();
var latencies=new ConcurrentBag<double>();
var health=Stopwatch.StartNew();
using var lifetime=new CancellationTokenSource(TimeSpan.FromSeconds(seconds+250));
try{
    for(int i=0;i<nodes;i++){
        device[i]=ECDsa.Create(ECCurve.NamedCurves.nistP256);
        tls[i]=TemporaryLeaf(i);
    }
    var enrolled=device.Select(x=>new DeviceGrant(x.ExportSubjectPublicKeyInfo(),true,false)).ToArray();
    for(int i=0;i<nodes;i++){
        journal[i]=new(Path.Combine(root,$"fixture-{i:D2}.sqlite"),network,enrolled);
        Write(i,"DEMO initial journal",false);
    }
    for(int i=0;i<nodes;i++)runtime[i]=Start(i);
    await Converge(Enumerable.Range(0,nodes).ToArray(),TimeSpan.FromSeconds(60));
    var initialElapsed=health.Elapsed.TotalSeconds;
    var stopped=runtime[0]!;
    await stopped.DisposeAsync();
    runtime[0]=null;
    Assert(stopped.Completion.IsCompletedSuccessfully,"Peer shutdown");
    bool refused=false;
    using(var probe=new TcpClient()){
        try{await probe.ConnectAsync(IPAddress.Loopback,ports[0],lifetime.Token);}
        catch(SocketException e) when(e.SocketErrorCode==SocketError.ConnectionRefused){refused=true;}
    }
    Assert(refused,"Stopped fixture must not listen");

    long startAt=Stopwatch.GetTimestamp();
    int total=checked(seconds*rate);
    var workers=Enumerable.Range(0,writers).Select(worker=>Task.Run(async ()=>{
        for(int ordinal=worker;ordinal<total;ordinal+=writers){
            lifetime.Token.ThrowIfCancellationRequested();
            var lag=TimeSpan.FromSeconds((double)ordinal/rate)-Stopwatch.GetElapsedTime(startAt);
            if(lag>TimeSpan.Zero)await Task.Delay(lag,lifetime.Token);
            Write(worker+1,"DEMO concurrent relay write",true);
        }
    },lifetime.Token));
    await Task.WhenAll(workers);
    var actualWriteDuration=Stopwatch.GetElapsedTime(startAt).TotalSeconds;
    Assert(latencies.Count==total,"Every scheduled operation was durably committed");
    Assert(journal[0].Offer(0,64).Count==nodes,"Closed journal may not receive later writes");
    await Converge(Enumerable.Range(1,nodes-1).ToArray(),TimeSpan.FromSeconds(85));

    var rejoin=Stopwatch.StartNew();
    runtime[0]=Start(0);
    await Converge(Enumerable.Range(0,nodes).ToArray(),TimeSpan.FromSeconds(90));
    Assert(journal.All(x=>x.CountUnsettled()==new Journal.Unsettled(0,0)),"All journals must be settled");
    using var digest=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach(var item in expected.OrderBy(x=>x.Key.ToString("N"),StringComparer.Ordinal)){
        digest.AppendData(Convert.FromHexString(item.Key.ToString("N")));
        digest.AppendData(Convert.FromHexString(item.Value));
    }
    string expectedHeads=Convert.ToHexString(digest.GetHashAndReset());
    Assert(journal.All(x=>x.EffectiveHeadFingerprint()==expectedHeads),
        "Applied heads must exactly equal the independent expected record map on all peers");
    var ordered=latencies.Order().ToArray();
    var process=Process.GetCurrentProcess();
    Console.WriteLine(JsonSerializer.Serialize(new{
        scope="SYNTHETIC_LOOPBACK_ONLY_NO_CLINICAL_ACCEPTANCE",
        topology="redundant ring, distinct journals, one test process",
        nodes,writers,targetCommitsPerSecond=rate,plannedLoadSeconds=seconds,
        committedWrites=latencies.Count,actualWriteDurationSeconds=Math.Round(actualWriteDuration,3),
        durableItemsPerPeer=expected.Count,initialConvergenceSeconds=Math.Round(initialElapsed,3),
        rejoinSeconds=Math.Round(rejoin.Elapsed.TotalSeconds,3),commitP95ms=Math.Round(ordered[(int)Math.Ceiling(ordered.Length*.95)-1],2),
        commitMaxMs=Math.Round(ordered[^1],2),peakWorkingSetBytes=process.PeakWorkingSet64
    }));
}finally{
    await Task.WhenAll(runtime.Where(r=>r is not null).Select(r=>r!.DisposeAsync().AsTask()));
    foreach(var item in journal)item?.Dispose();
    foreach(var cert in tls)cert?.Dispose();
    foreach(var key in device)key?.Dispose();
    Directory.Delete(root,true);
}

LocalPeerRuntime Start(int i) {
    var neighbors=new[]{(i+nodes-1)%nodes,(i+1)%nodes,(i+nodes-2)%nodes,(i+2)%nodes};
    return new(ports[i],journal[i],tls[i],neighbors.Select(j=>new LocalPeerRuntime.Peer(LoopbackLink.Pin(tls[j]),ports[j])));
}
void Write(int i,string value,bool measure){
    var id=Guid.NewGuid();var timer=Stopwatch.StartNew();
    var applied=journal[i].Publish(device[i],new RecordEdit(id,[],value));
    if(measure)latencies.Add(timer.Elapsed.TotalMilliseconds);
    Assert(expected.TryAdd(id,applied.Operation),"Each logical operation is unique");
}
async Task Converge(int[] active,TimeSpan timeout){
    var target=expected.Values.ToHashSet(StringComparer.Ordinal);
    using var check=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
    check.CancelAfter(timeout);
    while(true){
        var missing=active.Where(i=>!HaveAll(journal[i],target)).ToArray();
        if(missing.Length==0)return;
        try{await Task.Delay(TimeSpan.FromMilliseconds(500),check.Token);}
        catch(OperationCanceledException){throw new TimeoutException(
            $"Expected {target.Count} operations; unfinished journals: {string.Join(",",missing)}");}
    }
}
static bool HaveAll(Journal node,HashSet<string> expected){
    long after=0;var seen=new HashSet<string>(StringComparer.Ordinal);
    while(node.Offer(after,64) is {Count:>0} page){
        foreach(var item in page)seen.Add(Convert.ToHexString(SHA256.HashData(item.Change.Body)));
        after=page[^1].Sequence;
    }
    return seen.SetEquals(expected);
}
static void Assert(bool ok,string message){if(!ok)throw new InvalidOperationException(message);}
static int[] AllocatePorts(int count){
    var sockets=Enumerable.Range(0,count).Select(_=>new TcpListener(IPAddress.Loopback,0)).ToArray();
    try{
        foreach(var socket in sockets)socket.Start();
        return sockets.Select(s=>((IPEndPoint)s.LocalEndpoint).Port).ToArray();
    } finally {foreach(var socket in sockets)socket.Stop();}
}
static X509Certificate2 TemporaryLeaf(int node){
    using var rsa=RSA.Create(2048);
    var request=new CertificateRequest($"CN=NEOS synthetic local load {node}",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    using var generated=request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-2),DateTimeOffset.UtcNow.AddHours(2));
    return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12),"",
        OperatingSystem.IsWindows()?X509KeyStorageFlags.UserKeySet:X509KeyStorageFlags.EphemeralKeySet);
}
