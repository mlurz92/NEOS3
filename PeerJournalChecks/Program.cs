using System.Net;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Security.Cryptography;
using Neos.PeerJournal;
using Microsoft.Data.Sqlite;

var root = Path.Combine(Path.GetTempPath(), "neos3-journal-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
using var ka = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var kb = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var kr = ECDsa.Create(ECCurve.NamedCurves.nistP256);
using var ku = ECDsa.Create(ECCurve.NamedCurves.nistP256);
var network = Guid.NewGuid();
DeviceGrant[] grants = [
    new(ka.ExportSubjectPublicKeyInfo(), true, true),
    new(kb.ExportSubjectPublicKeyInfo(), true, false),
    new(kr.ExportSubjectPublicKeyInfo(), false, false)
];
Journal Node(string name) => new(Path.Combine(root, name + ".sqlite"), network, grants);
try {
    var a = Node("a"); var b = Node("b"); var c = Node("c");
    var id = Guid.NewGuid();var aux = Guid.NewGuid();
    var initial = a.Publish(ka, new(id, [], "DEMO Ausgang"), new(aux, [], "DEMO Zweite Zeile"));
    var original = a.Offer(0).Single().Change;
    b.Receive(original);
    Assert(b.Inspect(aux).Heads.Single().Value == "DEMO Zweite Zeile","Initialer Mehrdatensatz-Import");
    var left = a.Publish(ka, new RecordEdit(id,[initial.Operation],"DEMO A offline"));
    var right = b.Publish(kb, new RecordEdit(id,[initial.Operation],null));
    var sharedScope = a.Offer(1).Single().Change;
    var rightWire = b.Offer(1).Single().Change;
    a = Node("a"); b = Node("b");
    Assert(a.Inspect(id).Heads.Single().Operation == left.Operation &&
           b.Inspect(id).IsRetired, "Offline-Änderung und Löschung bleiben nach Neustart erhalten");
    Assert(c.Receive(rightWire).State == Receipt.Pending && c.Receive(sharedScope).State == Receipt.Pending &&
           c.Inspect(id).Heads.Length == 0, "Verspätete Vorgänger blockieren Anwendung ohne Teilzustände");
    c = Node("c");
    c.Receive(original); a.Receive(rightWire); b.Receive(sharedScope);
    Assert(a.Inspect(id).IsConflict && a.Inspect(id).Heads.Any(x => x.Value is null) &&
           a.Inspect(id).Heads.Any(x => x.Value == "DEMO A offline") &&
           a.Inspect(id).Heads.SequenceEqual(b.Inspect(id).Heads) &&
           a.Inspect(id).Heads.SequenceEqual(c.Inspect(id).Heads), "Konvergenz und sichtbarer Bearbeiten/Löschen-Konflikt");
    var replay = c.Receive(rightWire);
    Assert(replay.AlreadyPresent && replay.State == Receipt.Applied && c.Offer(0).Count == 3,
        "Erneute Zustellung ist idempotent");
    Expect<JournalConflict>(() => a.Publish(ka, new RecordEdit(id,[left.Operation],"DEMO überholt")),
        "Veralteter lokaler Stand wird abgelehnt");
    Expect<UnauthorizedAccessException>(() => a.Publish(kb,new RecordEdit(id,[left.Operation,right.Operation],"DEMO ohne Rolle",true)),
        "Bearbeiter ohne Auflösungsrecht kann Konflikt nicht schließen");
    var resolved = a.Publish(ka, new RecordEdit(id,[left.Operation,right.Operation],"DEMO entschieden",true));
    var resolution = a.Offer(0).Last().Change;
    b.Receive(resolution); c.Receive(resolution);
    Assert(new[]{a,b,c}.All(x => x.Inspect(id).Heads.Single().Operation == resolved.Operation),
        "Berechtigte manuelle Auflösung konvergiert auf allen drei Replikaten");
    var d = Node("d");
    d.Receive(resolution); d.Receive(sharedScope); d.Receive(rightWire);d.Receive(original);
    Assert(d.Inspect(id).Heads.SequenceEqual(a.Inspect(id).Heads) &&
           d.Inspect(aux).Heads.SequenceEqual(a.Inspect(aux).Heads),
        "Ein leeres Replikat rekonstruiert den Stand bei umgekehrter Übertragungsreihenfolge");
    var bad = Protocol.Sign(network,ka,[new(id,[resolved.Operation],"DEMO darf nicht teilweise erscheinen"),new(aux,[left.Operation],"DEMO falscher Vorgänger")]);
    Assert(a.Receive(bad).State == Receipt.Quarantined && a.Inspect(id).Heads.Single().Operation == resolved.Operation,
        "Fremder Vorgänger quarantänisiert den gesamten Mehrdatensatzvorgang");
    ulong unchanged = (ulong)a.Offer(0).Count;
    Expect<UnauthorizedAccessException>(() => a.Receive(Protocol.Sign(network,ku,[new(id,[],"DEMO fremdes Gerät")])),
        "Nicht eingetragenes Gerät abgewiesen");
    Expect<UnauthorizedAccessException>(() => a.Receive(Protocol.Sign(network,kr,[new(id,[],"DEMO Leser")])),
        "Lesegerät kann keine Änderung einspeisen");
    Expect<UnauthorizedAccessException>(() => a.Receive(Protocol.Sign(Guid.NewGuid(),ka,[new(id,[],"DEMO anderes Netz")])),
        "Signierte Änderung eines anderen Netzes abgewiesen");
    var changed = new SignedChange(original.Body.ToArray(), original.Signature);
    int offset = changed.Body.AsSpan().IndexOf("DEMO"u8);changed.Body[offset]=(byte)'X';
    Expect<CryptographicException>(() => a.Receive(changed), "Manipulierter Inhalt abgewiesen");
    Assert((ulong)a.Offer(0).Count == unchanged && a.Offer(0,1).Single().Sequence==1,
        "Abgewiesene Pakete nicht angeboten; Übertragung ist seitenweise möglich");

    using(var pageProbe=Node("atomic-receive-page")){
        var id1=Guid.NewGuid();var id2=Guid.NewGuid();
        var valid=Protocol.Sign(network,ka,[new RecordEdit(id1,[],"DEMO erste Seite")]);
        var forbidden=Protocol.Sign(network,ku,[new RecordEdit(id2,[],"DEMO nicht registriert")]);
        Expect<UnauthorizedAccessException>(()=>pageProbe.ReceivePage([valid,forbidden]),
            "Nicht autorisiertes Ereignis verwirft die ganze Übertragungsseite");
        Assert(pageProbe.Offer(0).Count==0&&pageProbe.Inspect(id1).Heads.Length==0,
            "Nicht bestätigte Übertragungsseite hinterlässt keine Teiländerung");
        var valid2=Protocol.Sign(network,kb,[new RecordEdit(id2,[],"DEMO zweite Seite")]);
        Assert(pageProbe.ReceivePage([valid,valid2]).All(x=>x.State==Receipt.Applied)&&pageProbe.Offer(0).Count==2,
            "Gültige Übertragungsseite schreibt beide Ereignisse in einer gemeinsamen Transaktion");
        Assert(pageProbe.ReceivePage([valid2,valid]).All(x=>x.AlreadyPresent)&&pageProbe.Offer(0).Count==2,
            "Wiederholung einer ganzen Übertragungsseite bleibt idempotent");
    }

    var path = Path.Combine(root, "legacy.sqlite");
    using (var sql = new SqliteConnection("Data Source="+path+";Pooling=False")) {
        sql.Open(); using var cmd = sql.CreateCommand();cmd.CommandText="CREATE TABLE legacy(v TEXT); INSERT INTO legacy VALUES('DEMO');";cmd.ExecuteNonQuery();
    }
    Expect<InvalidDataException>(() => new Journal(path,network,grants),
        "Bestehende Fremddatenbank nicht stillschweigend umgewidmet");

    var other = Guid.NewGuid();
    var initOther = a.Publish(ka,new RecordEdit(other,[],"DEMO Ausgang"));
    var initOtherWire = a.Offer(0).Last().Change;
    var directA = Protocol.Sign(network,ka,[new(other,[initOther.Operation],"DEMO A")]);
    var directB = Protocol.Sign(network,kb,[new(other,[initOther.Operation],"DEMO B")]);
    var da = a.Receive(directA);var db = a.Receive(directB);
    var mergeA=Protocol.Sign(network,ka,[new(other,[da.Operation,db.Operation],"DEMO Entscheidung A",true)]);
    var mergeB=Protocol.Sign(network,ka,[new(other,[db.Operation,da.Operation],"DEMO Entscheidung B",true)]);
    a.Receive(mergeA);a.Receive(mergeB);
    d.Receive(mergeB);d.Receive(directA);d.Receive(mergeA);d.Receive(initOtherWire);d.Receive(directB);
    Assert(a.Inspect(other).IsConflict && a.Inspect(other).Heads.SequenceEqual(d.Inspect(other).Heads),
        "Konkurrierende Konfliktauflösungen werden ebenfalls als Konflikt erhalten");
    var wide = Guid.NewGuid();
    var origin = a.Publish(ka,new RecordEdit(wide,[],"DEMO breite Änderung"));
    for (int i=0;i<Protocol.MaxParents+1;i++)
        a.Receive(Protocol.Sign(network,kb,[new(wide,[origin.Operation],"DEMO Zweig "+i)]));
    var allHeads = a.Inspect(wide).Heads;
    Assert(allHeads.Length==Protocol.MaxParents+1,"Breiter Konflikt bewahrt sämtliche Köpfe");
    a.Publish(ka,new RecordEdit(wide,allHeads.Take(Protocol.MaxParents).Select(h=>h.Operation).ToArray(),"DEMO Teilentscheidung",true));
    var residual = a.Inspect(wide).Heads;
    Assert(residual.Length==2&&residual.Any(h=>h.Operation==allHeads[^1].Operation),
        "Begrenzte Teilauflösung entfernt keinen unbeteiligten Konfliktkopf");
    a.Publish(ka,new RecordEdit(wide,residual.Select(h=>h.Operation).ToArray(),"DEMO endgültige Entscheidung",true));
    Assert(!a.Inspect(wide).IsConflict,"Konflikte über dem Paketlimit bleiben vollständig auflösbar");
    var observed = new LocalPeerRuntime.Round(DateTimeOffset.UtcNow,a.CountUnsettled(),
        [new(Protocol.Identity(ka),LocalPeerRuntime.Contact.HorizonReached,99)]);
    Assert(observed.Unsettled.Quarantined==1&&!observed.AllConfiguredHorizonsReached,
        "Erreichter Horizont mit Quarantäne darf nicht als vollständiger Stand gelten");
    var x = Node("tls-a");var y = Node("tls-b");
    using var t1 = TestCertificate();using var t2 = TestCertificate();using var unknown = TestCertificate();
    Guid uid = Guid.NewGuid();
    x.Publish(ka,new RecordEdit(uid,[],"DEMO X"));
    y.Publish(kb,new RecordEdit(uid,[],"DEMO Y"));
    var c12 = new LoopbackLink.PullCursor(LoopbackLink.Pin(t1),0);
    var c21 = new LoopbackLink.PullCursor(LoopbackLink.Pin(t2),0);
    c12 = await Pull(x,y,t1,t2,c12);
    c21 = await Pull(y,x,t2,t1,c21);
    Assert(c12.Sequence > 0 && c21.Sequence > 0 && x.Inspect(uid).IsConflict &&
           x.Inspect(uid).Heads.SequenceEqual(y.Inspect(uid).Heads),
        "Registrierte Testgeräte gleichen sich über bidirektionales mTLS im Loopback ab");
    var restored = Node("tls-restored");
    var replacementId = Guid.NewGuid();
    restored.Publish(ka,new RecordEdit(replacementId,[],"DEMO neuer Eintrag nach Restore"));
    Assert(c12.Sequence==1 && c12.Anchor is not null, "Empfang bestätigt einen inhaltlich gebundenen Übertragungsstand");
    var cursorAfterRestore = await Pull(restored,y,t1,t2,c12);
    Assert(cursorAfterRestore.Sequence==1 && cursorAfterRestore.Anchor!=c12.Anchor &&
           y.Inspect(replacementId).Heads.Single().Value=="DEMO neuer Eintrag nach Restore" &&
           y.Inspect(uid).IsConflict, "Restore beim Sender startet Wiederholung, ohne Empfängerdaten zu überschreiben");
    await Rejected(x,y,t1,unknown,LoopbackLink.Pin(t2));
    Console.WriteLine("OK Unbekanntes Transportzertifikat wird abgewiesen");
    var badPin = new LoopbackLink.PullCursor(LoopbackLink.Pin(unknown),0);
    await Rejected(x,y,t1,t2,LoopbackLink.Pin(t2),badPin);
    Console.WriteLine("OK Abweichender Ziel-Fingerprint wird abgewiesen");
    await RunLifecycle(Node,ka,kb);
    await RunAddressedMesh(Node,ka,kb);
    await RunSlowPeerIsolation(Node,ka,kb);

} finally { Directory.Delete(root, true); }

static void Assert(bool condition,string title) {
    if (!condition) throw new InvalidOperationException(title);
    Console.WriteLine("OK "+title);
}
static void Expect<T>(Action action,string title) where T:Exception {
    try { action(); } catch(T) {Console.WriteLine("OK "+title);return;}
    throw new InvalidOperationException(title);
}

static X509Certificate2 TestCertificate() {
    using var rsa = RSA.Create(2048);
    var request = new CertificateRequest("CN=NEOS Loopback Test",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
    using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5),DateTimeOffset.UtcNow.AddHours(1));
    return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pkcs12), "",
        OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet);
}
static async Task<LoopbackLink.PullCursor> Pull(Journal host,Journal dialer,X509Certificate2 hc,X509Certificate2 dc,LoopbackLink.PullCursor cursor) {
    var listener = new TcpListener(IPAddress.Loopback,0);
    listener.Start();
    try {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = LoopbackLink.ServeOneAsync(listener,host,hc,[LoopbackLink.Pin(dc)],limit.Token);
        var pull = LoopbackLink.PullOneAsync((IPEndPoint)listener.LocalEndpoint,dialer,dc,cursor,limit.Token);
        await Task.WhenAll(server,pull);
        return await pull;
    } finally {listener.Stop();}
}
static async Task Rejected(Journal host,Journal dialer,X509Certificate2 hc,X509Certificate2 dc,string allowed,
    LoopbackLink.PullCursor? cursor=null) {
    var listener = new TcpListener(IPAddress.Loopback,0);
    listener.Start();
    try {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var server = LoopbackLink.ServeOneAsync(listener,host,hc,[allowed],limit.Token);
        var pull = LoopbackLink.PullOneAsync((IPEndPoint)listener.LocalEndpoint,dialer,dc,
            cursor??new(LoopbackLink.Pin(hc),0),limit.Token);
        try { await Task.WhenAll(server,pull); } catch(Exception) when (pull.IsFaulted &&
           pull.Exception!.InnerExceptions.Any(e => e is AuthenticationException or IOException)) {return;}
        throw new InvalidOperationException("Nicht vertraute TLS-Gegenstelle hat Testdaten übertragen.");
    } finally {listener.Stop();}
}

static async Task RunLifecycle(Func<string,Journal> make,ECDsa ka,ECDsa kb) {
    using var c1=TestCertificate();using var c2=TestCertificate();using var c3=TestCertificate();
    var ports=AllocatePorts(4);
    var a=make("runtime-a");var b=make("runtime-b");var c=make("runtime-c");
    Guid va=Guid.NewGuid(),vb=Guid.NewGuid(),vc=Guid.NewGuid();
    a.Publish(ka,new RecordEdit(va,[],"DEMO A exklusiv"));
    b.Publish(kb,new RecordEdit(vb,[],"DEMO B exklusiv"));
    c.Publish(ka,new RecordEdit(vc,[],"DEMO C exklusiv"));
    var plus=Enumerable.Range(0,7).Select(_=>Guid.NewGuid()).ToArray();
    foreach(var id in plus)b.Publish(kb,new RecordEdit(id,[],"DEMO Seite"));
    var pa=new LocalPeerRuntime.Peer(LoopbackLink.Pin(c1),ports[0]);
    var pb=new LocalPeerRuntime.Peer(LoopbackLink.Pin(c2),ports[1]);
    var pc=new LocalPeerRuntime.Peer(LoopbackLink.Pin(c3),ports[2]);
    var period=TimeSpan.FromMilliseconds(150);
    await using var ar=new LocalPeerRuntime(pa.Port,a,c1,[pb,pc],period);
    var alone=await ar.FirstRound.WaitAsync(TimeSpan.FromSeconds(15));
    Assert(!alone.AllConfiguredHorizonsReached&&alone.Peers.Count==2&&a.Inspect(va).Heads.Length==1,
        "Erststart mit geschlossenen Peers weist keinen vollständigen Abgleich aus");
    Expect<IOException>(()=>{_ = new LocalPeerRuntime(ports[3],a,c2,[pc],period);},
        "Zweite laufende Sitzung mit demselben Journal wird abgewehrt");
    await using var br=new LocalPeerRuntime(pb.Port,b,c2,[pa,pc],period);
    await using var cr=new LocalPeerRuntime(pc.Port,c,c3,[pa,pb],period);
    var all=new[]{va,vb,vc}.Concat(plus).ToArray();
    bool Complete() => new[]{a,b,c}.All(j=>all.All(id=>j.Inspect(id).Heads.Length==1))&&
        new[]{ar,br,cr}.All(r=>r.LastCompletedRound?.AllConfiguredHorizonsReached==true);
    await Until(Complete,TimeSpan.FromSeconds(22));
    Console.WriteLine("OK Drei geöffnete Testpeers vereinigen exklusive Offline-Änderungen und mehrseitige Stände");
    await cr.DisposeAsync();
    Assert(cr.Completion.IsCompletedSuccessfully,"Schließen beendet alle Absende-/Empfangsaufgaben");
    await Until(()=>ar.LastCompletedRound?.Peers.Any(x=>x.CertificatePin==pc.CertificatePin&&x.Contact!=LocalPeerRuntime.Contact.HorizonReached)==true,
        TimeSpan.FromSeconds(10));
    using(var poke=new TcpClient()) {
        try {
            await poke.ConnectAsync(IPAddress.Loopback,pc.Port);
            throw new InvalidOperationException("Empfangsport ist nach Beenden noch offen.");
        } catch(SocketException e) when(e.SocketErrorCode==SocketError.ConnectionRefused) { }
    }
    Console.WriteLine("OK Nach Schließen ist der Empfangsport nicht erreichbar und der andere Peer meldet keinen vollständigen Zustand");
    var after=Guid.NewGuid();b.Publish(kb,new RecordEdit(after,[],"DEMO nach Schließen"));
    Assert(c.Inspect(after).Heads.Length==0,"Geschlossene Sitzung synchronisiert nicht weiter");
    await using var resumed=new LocalPeerRuntime(pc.Port,c,c3,[pa,pb],period);
    await Until(()=>c.Inspect(after).Heads.Length==1,TimeSpan.FromSeconds(20));
    Console.WriteLine("OK Wiederöffnen startet automatischen Nachlauf und gibt die Instanzsperre korrekt frei");

    var extra = make("runtime-fence-host");var receiver = make("runtime-fence-target");
    for(int n=0;n<6;n++)extra.Publish(ka,new RecordEdit(Guid.NewGuid(),[],"DEMO vor Abgleich"));
    var cursor=new LoopbackLink.PullCursor(LoopbackLink.Pin(c1),0);
    var first=await Page(extra,receiver,c1,c2,cursor,null);
    Assert(first.Horizon==6&&!first.Complete&&first.Cursor.Sequence==4,"Mehrseitiger Startabgleich ermittelt einen festen Horizont");
    var newer=Guid.NewGuid();extra.Publish(ka,new RecordEdit(newer,[],"DEMO während Abgleich"));
    var next=await Page(extra,receiver,c1,c2,first.Cursor,first.Horizon);
    Assert(next.Horizon==6&&next.Complete&&receiver.Inspect(newer).Heads.Length==0,
        "Neuere Änderung verfälscht den zuvor erfassten Start-Horizont nicht");
    var tail=await Page(extra,receiver,c1,c2,next.Cursor,null);
    Assert(tail.Horizon==7&&tail.Complete&&receiver.Inspect(newer).Heads.Length==1,
        "Nachfolgender Abgleich holt während des Starts eingegangene Änderung nach");

    var path1=make("runtime-prefix-first");var path2=make("runtime-prefix-restored");
    var keep=Guid.NewGuid();var missing=Guid.NewGuid();
    path1.Publish(ka,new RecordEdit(keep,[],"DEMO früherer Stand 1"));
    path2.Publish(ka,new RecordEdit(missing,[],"DEMO früherer Stand 2"));
    var equalTail=Protocol.Sign(path1Network(),ka,[new(Guid.NewGuid(),[],"DEMO gleiches letztes Paket")]);
    path1.Receive(equalTail);path2.Receive(equalTail);
    var baseline=await Page(path1,receiver,c1,c2,cursor,null);
    var changed=await Page(path2,receiver,c1,c2,baseline.Cursor,null);
    Assert(changed.Restarted&&changed.Cursor.Sequence==baseline.Cursor.Sequence&&changed.Cursor.Anchor==baseline.Cursor.Anchor&&
        changed.Cursor.Prefix!=baseline.Cursor.Prefix&&receiver.Inspect(keep).Heads.Length==1&&receiver.Inspect(missing).Heads.Length==1,
        "Gleiche Sequenz und gleiches letztes Paket verdecken abweichende Historie nicht");

    Guid path1Network()=>System.Text.Json.JsonSerializer.Deserialize<ChangeSet>(path1.Offer(0)[0].Change.Body)!.Network;
}
static async Task<LoopbackLink.PullPage> Page(Journal host,Journal dialer,X509Certificate2 hc,X509Certificate2 dc,
    LoopbackLink.PullCursor cursor,long? horizon) {
    var listener=new TcpListener(IPAddress.Loopback,0);
    listener.Start();
    try {
        using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var incoming=LoopbackLink.ServeOneAsync(listener,host,hc,[LoopbackLink.Pin(dc)],limit.Token);
        var outgoing=LoopbackLink.PullPageAsync((IPEndPoint)listener.LocalEndpoint,dialer,dc,cursor,horizon,limit.Token);
        await Task.WhenAll(incoming,outgoing);
        return await outgoing;
    }finally{listener.Stop();}
}
static async Task Until(Func<bool> ok,TimeSpan wait) {
    using var time=new CancellationTokenSource(wait);
    while(!ok())await Task.Delay(80,time.Token);
}
static int[] AllocatePorts(int count) {
    var sockets=Enumerable.Range(0,count).Select(_=>new TcpListener(IPAddress.Loopback,0)).ToArray();
    try {
        foreach(var socket in sockets)socket.Start();
        return sockets.Select(x=>((IPEndPoint)x.LocalEndpoint).Port).ToArray();
    } finally {foreach(var socket in sockets)socket.Stop();}
}

static async Task RunAddressedMesh(Func<string,Journal> make,ECDsa ka,ECDsa kb) {
    var ports=AllocatePorts(2);
    using var a=make("addressed-a"); using var b=make("addressed-b");
    using var ta=TestCertificate(); using var tb=TestCertificate();
    var pa=LoopbackLink.Pin(ta);var pb=LoopbackLink.Pin(tb);
    Expect<ArgumentException>(()=>{_ = new LocalPeerRuntime(ports[0],a,ta,[new(pb,ports[1],"8.8.8.8")],
        bindAddress:"192.168.10.2");},"Öffentliche Gegenstelle abgewiesen, bevor ein Socket öffnet");
    Expect<ArgumentException>(()=>{_ = new LocalPeerRuntime(ports[0],a,ta,[new(pb,ports[1],"192.168.10.3")],
        bindAddress:"0.0.0.0");},"Wildcard-Bindung abgewiesen");
    Expect<ArgumentException>(()=>{_ = new LocalPeerRuntime(ports[0],a,ta,[new(pb,ports[1],"127.0.0.1")],
        bindAddress:"192.168.10.2");},"LAN und Loopback lassen sich nicht vermischen");
    Expect<ArgumentException>(()=>{_ = new LocalPeerRuntime(ports[0],a,ta,[new(pb,ports[1],"localhost")],
        bindAddress:"127.0.0.1");},"DNS-Namen werden nicht aufgelöst");
    Expect<ArgumentException>(()=>{_ = new LocalPeerRuntime(ports[0],a,ta,[new(pb,ports[1],"127.1")],
        bindAddress:"127.0.0.1");},"Nur kanonische IP-Adressen sind zulässig");
    var idA=Guid.NewGuid();var idB=Guid.NewGuid();
    a.Publish(ka,new RecordEdit(idA,[],"DEMO Adressprofil A"));
    b.Publish(kb,new RecordEdit(idB,[],"DEMO Adressprofil B"));
    if(!OperatingSystem.IsLinux()) {
        await using var ar=new LocalPeerRuntime(ports[0],a,ta,[new(pb,ports[1],"127.0.0.1")],bindAddress:"127.0.0.1");
        await using var br=new LocalPeerRuntime(ports[1],b,tb,[new(pa,ports[0],"127.0.0.1")],bindAddress:"127.0.0.1");
        await Until(()=>a.Inspect(idB).Heads.Length==1&&b.Inspect(idA).Heads.Length==1,TimeSpan.FromSeconds(20));
        Console.WriteLine("OK Explizite IPv4-Bindung und registrierte Gegenstelle übertragen beide Journalstände");
    } else {
        await using var ar=new LocalPeerRuntime(ports[0],a,ta,[new(pb,ports[0],"127.0.0.2")],bindAddress:"127.0.0.1");
        await using(var wrong=new LocalPeerRuntime(ports[0],b,tb,[new(pa,ports[0],"127.0.0.1")],bindAddress:"127.0.0.3")) {
            var rejected=await wrong.FirstRound.WaitAsync(TimeSpan.FromSeconds(15));
            Assert(rejected.Peers.Single().Contact==LocalPeerRuntime.Contact.Rejected&&b.Inspect(idA).Heads.Length==0,
                "Gültiges Zertifikat von nicht eingetragener Quelladresse erhält kein Journal");
        }
        await using var br=new LocalPeerRuntime(ports[0],b,tb,[new(pa,ports[0],"127.0.0.1")],bindAddress:"127.0.0.2");
        await Until(()=>a.Inspect(idB).Heads.Length==1&&b.Inspect(idA).Heads.Length==1,TimeSpan.FromSeconds(20));
        Console.WriteLine("OK Adressgebundene Kommunikation auf zwei verschiedenen lokalen IPs");
    }
}

static async Task RunSlowPeerIsolation(Func<string,Journal> make,ECDsa ka,ECDsa kb) {
    var ports=AllocatePorts(2);
    using var a=make("slow-host"); using var b=make("normal-peer");
    using var ta=TestCertificate(); using var tb=TestCertificate();
    Guid id=Guid.NewGuid();
    a.Publish(ka,new RecordEdit(id,[],"DEMO trotz verzögertem Sitzungsaufbau"));
    await using var ar=new LocalPeerRuntime(ports[0],a,ta,[new(LoopbackLink.Pin(tb),ports[1])]);
    using var slow=new TcpClient(AddressFamily.InterNetwork);
    using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(7));
    await slow.ConnectAsync(IPAddress.Loopback,ports[0],limit.Token);
    await Task.Delay(150,limit.Token);
    await using var br=new LocalPeerRuntime(ports[1],b,tb,[new(LoopbackLink.Pin(ta),ports[0])]);
    var round=await br.FirstRound.WaitAsync(limit.Token);
    Assert(round.AllConfiguredHorizonsReached&&b.Inspect(id).Heads.Length==1,
        "Verzögerter TLS-Aufbau eines Peers blockiert den unabhängigen Abgleich nicht");
    var wait=System.Diagnostics.Stopwatch.StartNew();
    await ar.DisposeAsync();
    Assert(ar.Completion.IsCompletedSuccessfully&&wait.Elapsed<TimeSpan.FromSeconds(5),
        "Beenden schließt auch einen laufenden TLS-Aufbau");
}
