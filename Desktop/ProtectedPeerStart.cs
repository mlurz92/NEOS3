#if NEOS_CIPHER
using System.IO;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Neos.PeerJournal;

namespace Neos.Desktop;

// Protected candidate startup. Only provisioned synthetic profiles, no legacy or plaintext fallback.
internal static class ProtectedPeerStart {
 const string TestDomain="neos3-protected-synthetic-v1";
 internal sealed record Profile(string Domain,Guid Network,string TlsCertificate,string AuthorCertificate,int Port,
     LocalPeerRuntime.Peer[] Registered,DeviceGrant[] DeviceGrants,string? BindAddress=null,
     SignedPeerRole? UserRole=null,byte[]? ItAnchor=null,byte[]? SecurityAnchor=null,long MinimumRoleEpoch=0,SignedPeerRole? SecurityManifest=null,string? BackupFolder=null,int BackupIntervalHours=24,bool RequireVerifiedFreshness=true);
 private sealed record Session(Journal Journal,LocalPeerRuntime Runtime,AuthorizedPeerData Data,ECDsa Author,
     X509Certificate2 SigningCertificate,X509Certificate2 TlsCertificate,ProtectedPeerBackup? Backup,PeerOfflineGuard? Freshness):IAsyncDisposable {
    public async ValueTask DisposeAsync(){
     Data.Session.End();
     try{try{if(Backup is not null)await Backup.DisposeAsync().ConfigureAwait(false);}
         finally{await Runtime.DisposeAsync().ConfigureAwait(false);}}
     finally{Journal.Dispose();Author.Dispose();SigningCertificate.Dispose();TlsCertificate.Dispose();}
    }
 }

 public static int Run(Application app){
    var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NEOS3","Peer-Testprofil");
    app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
    using var cancellation=new CancellationTokenSource();
    Task<Session>? opening=null;
    var notice=new TextBlock{Text="Geschütztes Peer-Testprofil wird geprüft …",Margin=new(12),TextWrapping=TextWrapping.Wrap,FontSize=15};
    var proceed=new Button{Content="Mit lokalem fiktivem Stand fortfahren",Visibility=Visibility.Collapsed,Margin=new(12),Padding=new(8)};
    var screen=new StackPanel{Margin=new(14)};
    screen.Children.Add(notice);screen.Children.Add(proceed);
    var splash=new Window{Title="NEOS3 · geschützter Peer-Teststart",Width=570,Height=245,MinWidth=480,Content=screen,
        WindowStartupLocation=WindowStartupLocation.CenterScreen};
    bool handingOver=false;
    splash.Closed+=(_,_)=>{if(!handingOver){ cancellation.Cancel();app.Shutdown(); }};
    splash.ContentRendered+=async (_,_)=>{
     if(opening is not null)return;
     opening=Task.Run(()=>Open(root,FindLocalCertificate),cancellation.Token);
     try{
      var session=await opening;
      LocalPeerRuntime.Round round;
      try{round=await session.Runtime.FirstRound.WaitAsync(cancellation.Token);}
      catch(OperationCanceledException) when(session.Runtime.RequiresRestart){
       notice.Text="Die Sicherheitsrichtlinie hat sich geändert. Bitte NEOS neu starten.";
       return;
      }
      if(cancellation.IsCancellationRequested)return;
      if(session.Freshness is not null){
       try{session.Freshness.Observe(round);session.Freshness.Demand();}
       catch(UnauthorizedAccessException){
        notice.Text="Kein gültiger Peer-Frischenachweis. Ohne verifizierten Abgleich oder nach Ablauf von 72 Stunden bleibt der Fachzugriff gesperrt.";
        return;
       }
      }
      if(round.AllConfiguredHorizonsReached){ShowModuleWindow(session);return;}
      notice.Text="Kein vollständiger Abgleich mit den konfigurierten Test-Peers. Der lokale Stand ist verschlüsselt, aber nur für fiktive Daten.";
      proceed.Visibility=Visibility.Visible;
      proceed.Click+=(_,_)=>{
       try{ShowModuleWindow(session);}
       catch(Exception){session.Data.Session.End();proceed.Visibility=Visibility.Collapsed;
        notice.Text="Das geschützte Testfenster konnte nicht geöffnet werden. Bitte NEOS neu starten.";}
      };
     }catch(OperationCanceledException) when(cancellation.IsCancellationRequested){}
     catch(Exception){
      notice.Text="Geschützter Teststart gesperrt. Profil, Windows-Zertifikate, Rollenfreigaben, Schlüssel und Peer-Journal müssen gemeinsam bereitgestellt sein. Es wurde kein Ersatz-Datenbestand geöffnet.";
     }
    };
    void ShowModuleWindow(Session session){
     if(handingOver||cancellation.IsCancellationRequested)return;
     if(!session.Data.Session.IsActive){proceed.Visibility=Visibility.Collapsed;notice.Text="Sitzung abgelaufen. NEOS erneut starten.";return;}

     var window=new MainWindow(session.Data,session.Runtime){Title="NEOS3 · Geschützter Peer-Test · Fiktive Daten"};
     ProtectWindowSession(app,window,session.Data,session.Runtime,session.Freshness);
     if(session.Backup is { } backup){
       backup.Start();
       string title=window.Title;
       var indicator=new DispatcherTimer{Interval=TimeSpan.FromSeconds(2)};
       indicator.Tick+=(_,_)=>window.Title=title+" · "+backup.Status;
       indicator.Start();window.Closed+=(_,_)=>indicator.Stop();
     }
     window.Closed+=(_,_)=>app.Shutdown();
     handingOver=true;
     app.MainWindow=window;
     window.Show();
     splash.Close();
    }
    try{return app.Run(splash);}
    finally{
     cancellation.Cancel();
     if(opening is not null){
      try{opening.GetAwaiter().GetResult().DisposeAsync().AsTask().GetAwaiter().GetResult();}
      catch(Exception){/* fail-closed startup already displayed the safe message; no key or path logging */}
     }
    }
 }

 private static void ProtectWindowSession(Application app,Window window,AuthorizedPeerData data,LocalPeerRuntime runtime,PeerOfflineGuard? freshness=null){
    var role=data.Session;
    long lastInput=Stopwatch.GetTimestamp();
    var timer=new DispatcherTimer(DispatcherPriority.Send){Interval=TimeSpan.FromSeconds(1)};
    var input=InputManager.Current;
    bool locking=false,checking=false;
    void CloseProtected(){
     role.End();
     if(locking)return;
     locking=true;timer.Stop();
     try{
      foreach(Window item in app.Windows.Cast<Window>().ToArray())item.Hide();
      if(runtime.RequiresRestart)MessageBox.Show(
        "Die Sicherheitsrichtlinie hat sich geändert. Bitte NEOS neu starten.",
        "NEOS3 · Geschützte Sitzung",MessageBoxButton.OK,MessageBoxImage.Information);
     }finally{app.Shutdown();}
    }
    void ResetActivity(object sender,PreProcessInputEventArgs e){
     if(e.StagingItem.Input is KeyEventArgs {IsDown:true} or MouseButtonEventArgs {ButtonState:MouseButtonState.Pressed})
      lastInput=Stopwatch.GetTimestamp();
    }
    void SessionChanged(object sender,SessionSwitchEventArgs e){
     if(e.Reason is not (SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff or
       SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect))return;
     role.End();_ = window.Dispatcher.BeginInvoke(DispatcherPriority.Send,new Action(CloseProtected));
    }
    timer.Tick+=async (_,_)=>{
     if(runtime.RequiresRestart||!role.IsActive||Stopwatch.GetElapsedTime(lastInput)>=TimeSpan.FromMinutes(10)){CloseProtected();return;}
     if(checking)return;
     checking=true;
     try{await Task.Run(()=>{
      if(freshness is not null){freshness.Observe(runtime.LastCompletedRound);freshness.Checkpoint();}
      data.SecurityStatus();
     });}
     catch(UnauthorizedAccessException){CloseProtected();}
     catch(Exception){CloseProtected();}
     finally{checking=false;}
    };
    SystemEvents.SessionSwitch+=SessionChanged;
    input.PreProcessInput+=ResetActivity;
    window.Closed+=(_,_)=>{
     role.End();timer.Stop();input.PreProcessInput-=ResetActivity;SystemEvents.SessionSwitch-=SessionChanged;
    };
    timer.Start();
 }

 internal static int Smoke(Application app,string report){
    string root=Path.Combine(Path.GetTempPath(),"neos3-protected-start-"+Guid.NewGuid().ToString("N"));
    var lines=new List<string>();
    string backupRoot=root+"-archives";
    Directory.CreateDirectory(root);Directory.CreateDirectory(backupRoot);
    try{
     try{Open(root,_=>throw new InvalidOperationException("Profilprüfung muss vor Zertifikatszugriff liegen."));
         throw new InvalidOperationException("Start mit fehlendem Profil war möglich.");}
     catch(FileNotFoundException){
      if(File.Exists(Path.Combine(root,"peer.sqlite")))throw new InvalidOperationException("Fehlendes Profil erzeugte eine Datenbank.");
      lines.Add("OK Geschützter Start: keine Ersatzdatenbank bei fehlender Bereitstellung");
     }
     Guid network=Guid.NewGuid(), ns=Guid.NewGuid();
     using var author=ECDsa.Create(ECCurve.NamedCurves.nistP256);
     using var tlsRsa=RSA.Create(2048);
     using var signer=TestCertificate(new CertificateRequest("CN=NEOS Protected Test Author",author,HashAlgorithmName.SHA256));
     using var tls=TestCertificate(new CertificateRequest("CN=NEOS Protected Test TLS",tlsRsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1));
     int port=17000+RandomNumberGenerator.GetInt32(40000);
     DeviceGrant[] grants=[new(author.ExportSubjectPublicKeyInfo(),true,true,true)];
     using var it=ECDsa.Create(ECCurve.NamedCurves.nistP256);
     using var security=ECDsa.Create(ECCurve.NamedCurves.nistP256);
     var now=DateTimeOffset.UtcNow;
     var role=new PeerRoleDocument(PeerRoleSession.SyntheticDomain,network,Protocol.Identity(author),WindowsSid(),
       1,now.AddMinutes(-1),now.AddMinutes(15),[new("tasks",PeerPermission.Read|PeerPermission.Create)],PeerSpecial.Aggregate);
     SignedPeerRole Sign<T>(T p){
       var body=JsonSerializer.SerializeToUtf8Bytes(p);
       return new(body,it.SignData(body,HashAlgorithmName.SHA256),security.SignData(body,HashAlgorithmName.SHA256));
     }
     var profile=new Profile(TestDomain,network,Pin(tls),Pin(signer),port,[],grants,"127.0.0.1",
       Sign(role),it.ExportSubjectPublicKeyInfo(),security.ExportSubjectPublicKeyInfo(),1,
       Sign(new PeerSecurityDocument(PeerSecurityPolicy.Domain,network,1,[],now.AddMinutes(-1),now.AddHours(1))),backupRoot,RequireVerifiedFreshness:false);
     void SaveProfile(Profile p){
       var clean=JsonSerializer.SerializeToUtf8Bytes(p);
       try{File.WriteAllBytes(Path.Combine(root,"activation.dpapi"),
           ProtectedData.Protect(clean,"NEOS3-protected-peer-profile-v1"u8.ToArray(),DataProtectionScope.CurrentUser));}
       finally{CryptographicOperations.ZeroMemory(clean);}
     }
     X509Certificate2 FixtureCertificate(string pin){
       var bytes=(pin==Pin(signer)?signer:tls).Export(X509ContentType.Pkcs12);
       try{return X509CertificateLoader.LoadPkcs12(bytes,"",X509KeyStorageFlags.UserKeySet);}
       finally{CryptographicOperations.ZeroMemory(bytes);}
     }
     SaveProfile(profile with {UserRole=Sign(role with {Sid="S-1-5-7"})});
     try{
       Open(root,FixtureCertificate);
       throw new InvalidOperationException("Nicht passendes Windows-Konto hat den Test gestartet.");
     }catch(UnauthorizedAccessException){
       lines.Add("OK Geschützter Start: falsches Windows-Konto vor Datenbankzugriff abgewiesen");
     }
     SaveProfile(profile);
     string keyPath=Path.Combine(root,"peer.key.dpapi");
     WindowsPeerKey.Generate(keyPath,network);
     WindowsPeerKey.Generate(Path.Combine(root,"backup.key.dpapi"),network);
     byte[] dbKey=WindowsPeerKey.Read(keyPath,network);
     byte[] archiveKey=RandomNumberGenerator.GetBytes(32);
     try{
      var source=Path.Combine(root,"demo-source.sqlite");
      var archive=Path.Combine(root,"demo-source.aes");
      var legacy=new Neos.Store(source,"DEMO Schutzprüfung");legacy.Initialize();legacy.Seed();
      var plan=LegacyMigration.Inspect(source,network,ns);
      LegacyMigration.SaveIndependentArchive(source,plan,archive,archiveKey);
      using var seeded=Journal.OpenEncrypted(Path.Combine(root,"peer.sqlite"),network,grants,dbKey);
      LegacyMigration.ApplyApprovedArchive(seeded,author,plan,archive,archiveKey);
     }finally{CryptographicOperations.ZeroMemory(dbKey);CryptographicOperations.ZeroMemory(archiveKey);}
     var session=Open(root,FixtureCertificate);
     try{
      var first=session.Runtime.FirstRound.WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
      if(first.AllConfiguredHorizonsReached||session.Data.Read("tasks").Rows.Count<1)
       throw new InvalidOperationException("Geschützter Offline-Start meldet falschen Stand.");
      lines.Add("OK Geschützter Start: gültiger Windows-Umschlag und verschlüsselte Fachreplik geöffnet");
      lines.Add("OK Geschützter Start: fehlende Gegenstellen bleiben als Teilstand erkennbar");
      session.Data.Save("tasks",null,0,new Dictionary<string,string?>{
       ["title"]="DEMO verschlüsselt gespeichert",["day"]="2030-01-07",["status"]="Offen",["priority"]="Normal"});
      if(!session.Data.Read("tasks").Rows.Cast<System.Data.DataRow>().Any(r=>Equals(r["title"],"DEMO verschlüsselt gespeichert")))
       throw new InvalidOperationException("Geschützter Fachschreibpfad ist nicht lesbar.");
      lines.Add("OK Geschützter Start: Fachänderung mit Windows-Geräteschlüssel im Journal gespeichert");
      try{session.Data.Read("patients");throw new InvalidOperationException("Patienten ohne Leserecht sichtbar.");}
      catch(UnauthorizedAccessException){lines.Add("OK Geschützter Start: Patientenansicht ohne Rollenrecht gesperrt");}
      if(session.Backup is null||!session.Backup.RunOnce(CancellationToken.None)||session.Backup.RunOnce(CancellationToken.None)||
         Directory.GetFiles(backupRoot,"*.neosbackup").Length!=1)
       throw new InvalidOperationException("Periodische Sicherung wurde nicht idempotent vorgesehen.");
      lines.Add("OK Geschützter Start: Windows-Sicherungszyklus erstellt genau ein fälliges verschlüsseltes Archiv");
      var unavailable=new ProtectedPeerBackup(session.Journal,network,root,backupRoot+"-missing",24);
      try{
       try{unavailable.RunOnce(CancellationToken.None);throw new InvalidOperationException("Fehlendes Sicherungsziel quittiert.");}
       catch(IOException){
        if(session.Backup.RunOnce(CancellationToken.None))throw new InvalidOperationException("Letzte erfolgreiche Sicherung ging verloren.");
        lines.Add("OK Geschützter Start: ausgefallenes Sicherungsziel ersetzt keinen bestätigten Sicherungsbeleg");
       }
      }finally{unavailable.DisposeAsync().AsTask().GetAwaiter().GetResult();}
      var window=new MainWindow(session.Data,session.Runtime){ShowInTaskbar=false,Left=-1600};
      ProtectWindowSession(app,window,session.Data,session.Runtime);
      Exception? uiFailure=null;
      bool checkedScreens=false;
      window.ContentRendered+=async (_,_)=>{
       try{
        await window.CheckRoleScreens();
        checkedScreens=true;
        lines.Add("OK Geschützter Start: Aufgaben, gesperrte Patienten und reine Aggregate nativ geprüft");
        session.Data.Session.End();
       }catch(Exception e){uiFailure=e;app.Shutdown(2);}
      };
      int result=app.Run(window);
      if(result!=0||uiFailure is not null||!checkedScreens||window.IsVisible)
       throw new InvalidOperationException("Geschützte Rollenansicht oder Schließen beim Sitzungsende nicht bestätigt.",uiFailure);
      lines.Add("OK Geschützter Start: beendete Sitzung blendet die Windows-Ansicht aus");
      try{session.Data.Read("tasks");throw new InvalidOperationException("Sitzungsende wurde ignoriert.");}
      catch(UnauthorizedAccessException){lines.Add("OK Geschützter Start: Sitzungsende sperrt Fachzugriff");}

     }finally{session.DisposeAsync().AsTask().GetAwaiter().GetResult();}
     var renewal=Sign(new PeerSecurityDocument(PeerSecurityPolicy.Domain,network,2,[],now.AddMinutes(-1),now.AddHours(1)));
     StagePolicy(root,network,renewal);
     if(PeerSecurityPolicy.SelectStartup(profile.SecurityManifest!,ReadStagedPolicy(root,network),
         profile.ItAnchor!,profile.SecurityAnchor!,network).Epoch!=2)
       throw new InvalidOperationException("Zwischengespeicherte Richtlinie wurde nicht übernommen.");
     lines.Add("OK Geschützter Start: DPAPI-Ablage stellt die signierte neuere Richtlinie beim Start bereit");
     var tag=PeerSecurityPolicy.Verify(renewal,profile.ItAnchor!,profile.SecurityAnchor!,network).Tag;
     var guard=ProtectedPeerFreshness.Open(root,network,Protocol.Identity(author),tag);
     try{guard.Demand();throw new InvalidOperationException("Erststart ohne bestätigten Peer war möglich.");}
     catch(UnauthorizedAccessException){}
     guard.Observe(new(DateTimeOffset.UtcNow,new(0,0),[new(Pin(tls),LocalPeerRuntime.Contact.HorizonReached,0)]));
     ProtectedPeerFreshness.Open(root,network,Protocol.Identity(author),tag).Demand();
     lines.Add("OK Geschützter Start: Peer-Frischenachweis bleibt nach Neuöffnung in separater DPAPI-Datei erhalten");

     File.WriteAllLines(report,lines);return 0;
    }catch(Exception e){File.WriteAllText(report,"FAILED: "+e);return 2;}
    finally{Directory.Delete(root,true);Directory.Delete(backupRoot,true);}
 }
 private static string Pin(X509Certificate2 cert)=>cert.GetCertHashString(HashAlgorithmName.SHA256);
 private static X509Certificate2 TestCertificate(CertificateRequest request)=>
    request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3),DateTimeOffset.UtcNow.AddHours(2));

 private static string WindowsSid(){
    using var identity=WindowsIdentity.GetCurrent();
    return identity.User?.Value??throw new AuthenticationException("Windows-Identität fehlt.");
 }

 private static Session Open(string root,Func<string,X509Certificate2> certificates){
    string activation=ProtectedLocalPath.FileAt(Path.Combine(root,"activation.dpapi"));
    var profile=ReadProfile(activation);
    if(profile.Domain!=TestDomain||profile.Network==Guid.Empty||profile.Port is <1024 or >65535
       ||profile.Registered is null||profile.DeviceGrants is not {Length:>0 and <=20}
       ||profile.UserRole is null||profile.ItAnchor is null||profile.SecurityAnchor is null||profile.MinimumRoleEpoch<1
       ||profile.SecurityManifest is null||!Finger(profile.TlsCertificate)||!Finger(profile.AuthorCertificate)||
       string.Equals(profile.TlsCertificate,profile.AuthorCertificate,StringComparison.Ordinal))
     throw new AuthenticationException("Ungültiges geschütztes Testprofil.");
    X509Certificate2? signing=null,tls=null;ECDsa? author=null;Journal? journal=null;LocalPeerRuntime? runtime=null;PeerRoleSession? role=null;ProtectedPeerBackup? backup=null;
    try{
     signing=certificates(profile.AuthorCertificate);
     tls=certificates(profile.TlsCertificate);
     if (Pin(signing)!=profile.AuthorCertificate||Pin(tls)!=profile.TlsCertificate)
      throw new AuthenticationException("Zertifikatsfingerabdruck weicht von der lokalen Konfiguration ab.");
     author=signing.GetECDsaPrivateKey()??throw new AuthenticationException("Kein lokaler Signaturschlüssel.");
     if(!profile.DeviceGrants.Any(g=>g is not null&&g.PublicKey is not null&&
        g.PublicKey.AsSpan().SequenceEqual(author.ExportSubjectPublicKeyInfo())))
      throw new AuthenticationException("Lokaler Autor fehlt in der Gerätefreigabe.");
     role=PeerRoleSession.Verify(profile.UserRole,profile.ItAnchor,profile.SecurityAnchor,profile.Network,
         Protocol.Identity(author),WindowsSid(),profile.MinimumRoleEpoch);
     var policy=PeerSecurityPolicy.SelectStartup(profile.SecurityManifest,ReadStagedPolicy(root,profile.Network),
        profile.ItAnchor,profile.SecurityAnchor,profile.Network);
     if(!policy.AllowsSession(role))throw new UnauthorizedAccessException("Verifizierte Benutzerrolle ist gesperrt.");
     string database=Path.Combine(root,"peer.sqlite");
     byte[] key=WindowsPeerKey.Read(Path.Combine(root,"peer.key.dpapi"),profile.Network);
     try{journal=Journal.OpenEncrypted(database,profile.Network,profile.DeviceGrants,key,requireExisting:true,securityPolicy:policy);}
     finally{CryptographicOperations.ZeroMemory(key);}
     var freshness=profile.RequireVerifiedFreshness?ProtectedPeerFreshness.Open(root,profile.Network,Protocol.Identity(author),policy.Tag):null;
     var data=new AuthorizedPeerData(journal,author,role,freshness is null?null:freshness.Demand);
     // Refuse to show an unverified bootstrap, an empty standby, or a projected conflict.
     data.ValidateProjection();
     if(profile.BackupFolder is not null)
        backup=new(journal,profile.Network,root,profile.BackupFolder,profile.BackupIntervalHours);
     runtime=new LocalPeerRuntime(profile.Port,journal,tls,profile.Registered,bindAddress:profile.BindAddress,
       stagePolicy:update=>{StagePolicy(root,profile.Network,update.Manifest);role.End();});
     return new(journal,runtime,data,author,signing,tls,backup,freshness);
    }catch{
     try{try{backup?.DisposeAsync().AsTask().GetAwaiter().GetResult();}
      finally{runtime?.DisposeAsync().AsTask().GetAwaiter().GetResult();}}
     finally{role?.End();journal?.Dispose();author?.Dispose();signing?.Dispose();tls?.Dispose();}
     throw;
    }
 }
 private static byte[] PolicyEntropy(Guid network)=>System.Text.Encoding.UTF8.GetBytes("NEOS3-staged-peer-security-v1:"+network.ToString("N"));
 private static SignedPeerRole? ReadStagedPolicy(string root,Guid network){
    var path=ProtectedLocalPath.FileAt(Path.Combine(root,"peer-policy.dpapi"));
    FileStream file;
    try{file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);}
    catch(FileNotFoundException){return null;}
    using(file){
     if(file.Length is <24 or >400*1024)throw new IOException("Ungültige lokale Richtliniendatei.");
     byte[] blob=new byte[(int)file.Length];file.ReadExactly(blob);
     byte[] raw=ProtectedData.Unprotect(blob,PolicyEntropy(network),DataProtectionScope.CurrentUser);
     try{return JsonSerializer.Deserialize<SignedPeerRole>(raw)??throw new IOException("Zugestellte Richtlinie fehlt.");}
     finally{CryptographicOperations.ZeroMemory(raw);}
    }
 }
 private static void StagePolicy(string root,Guid network,SignedPeerRole signed){
    var path=ProtectedLocalPath.FileAt(Path.Combine(root,"peer-policy.dpapi"));
    string temp=ProtectedLocalPath.FileAt(Path.Combine(root,".peer-policy-"+Guid.NewGuid().ToString("N")+".part"));
    byte[] raw=JsonSerializer.SerializeToUtf8Bytes(signed);
    try{
     byte[] blob=ProtectedData.Protect(raw,PolicyEntropy(network),DataProtectionScope.CurrentUser);
     using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
      file.Write(blob);file.Flush(flushToDisk:true);
     }
     File.Move(temp,path,overwrite:true);
    }finally{CryptographicOperations.ZeroMemory(raw);File.Delete(temp);}
 }
 private static Profile ReadProfile(string path){
    using var file=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
    if(file.Length is <24 or >65536)throw new IOException("Ungültige Testprofillänge.");
    byte[] blob=new byte[(int)file.Length];file.ReadExactly(blob);
    byte[] clean=ProtectedData.Unprotect(blob,"NEOS3-protected-peer-profile-v1"u8.ToArray(),DataProtectionScope.CurrentUser);
    try{return JsonSerializer.Deserialize<Profile>(clean)??throw new IOException("Geschütztes Profil ist leer.");}
    finally{CryptographicOperations.ZeroMemory(clean);}
 }
 private static X509Certificate2 FindLocalCertificate(string pin){
    using var store=new X509Store(StoreName.My,StoreLocation.CurrentUser);
    store.Open(OpenFlags.ReadOnly);
    var now=DateTime.UtcNow;
    X509Certificate2? found=null;
    foreach(var cert in store.Certificates){
     if(found is null&&cert.HasPrivateKey&&cert.NotBefore.ToUniversalTime()<=now&&cert.NotAfter.ToUniversalTime()>=now&&
        string.Equals(cert.GetCertHashString(HashAlgorithmName.SHA256),pin,StringComparison.Ordinal))found=cert;
     else cert.Dispose();
    }
    return found??throw new AuthenticationException("Registriertes Windows-Zertifikat nicht verfügbar.");
 }
 private static bool Finger(string pin)=>pin is { Length:64 }&&pin.All(ch=>ch is >= 'A' and <= 'F' or >= '0' and <= '9');
}
#endif
