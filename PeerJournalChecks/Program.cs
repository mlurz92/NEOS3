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
