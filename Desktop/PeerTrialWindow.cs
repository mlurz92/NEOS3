using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Runtime.CompilerServices;
using System.Security.Cryptography.X509Certificates;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Neos.PeerJournal;

namespace Neos.Desktop;

// Isolated, synthetic WPF vertical slice. Never loads the live NEOS database or opens a LAN listener.
internal sealed class PeerTrialWindow : Window {
 readonly PeerTrial demo;
 readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(300)};
 readonly TextBlock connection=new(){TextWrapping=TextWrapping.Wrap,FontSize=15};
 readonly TextBlock detail=new(){TextWrapping=TextWrapping.Wrap};
 readonly TextBlock outcome=new(){TextWrapping=TextWrapping.Wrap};
 readonly TextBox draft=new(){MinWidth=240,MaxLength=120,Margin=new(0,7,0,9),Padding=new(8,5,8,5)};
 readonly Button offline=new(){Content="Offline im Test weiterarbeiten",Margin=new(0,0,8,0)};
 readonly Button reload=new(){Content="Aktuellen Stand übernehmen",Margin=new(0,0,8,0)};
 readonly Button save=new(){Content="Aufgabe lokal speichern",Margin=new(0,0,8,0)};
 readonly Button peer=new(){Content="Test-Gegenstelle öffnen",Margin=new(0,0,8,0)};
 readonly ComboBox variants=new(){MinWidth=200,Margin=new(0,8,8,4)};
 readonly Button resolve=new(){Content="Ausgewählte Variante bestätigen",Margin=new(0,8,0,4)};
 readonly WrapPanel conflictBar=new(){Visibility=Visibility.Collapsed};
 readonly TaskCompletionSource closed=new(TaskCreationOptions.RunContinuationsAsynchronously);
 bool acknowledged, wasReachable, busy, closing, readyToClose;
 string[]? editHeads;
 string[] conflictHeads=[];
 Task background=Task.CompletedTask;
 Exception? shutdownError;

 PeerTrialWindow(PeerTrial demo) {
  this.demo=demo;
  Title="NEOS3 · Peer-Testfenster · Nur fiktive Daten";
  Width=820;Height=445;MinWidth=530;MinHeight=370;
  WindowStartupLocation=WindowStartupLocation.CenterScreen;FontSize=14;
  var body=new StackPanel{Margin=new(23)};
  body.Children.Add(new TextBlock{Text="Peer-Arbeitsablauf",FontSize=29,FontWeight=FontWeights.SemiBold});
  body.Children.Add(new TextBlock{Text="Entwicklungsnachweis · isolierte Demoaufgabe · kein Kliniknetz",Margin=new(0,0,0,14)});
  AutomationProperties.SetLiveSetting(connection,AutomationLiveSetting.Polite);
  AutomationProperties.SetLiveSetting(outcome,AutomationLiveSetting.Polite);
  body.Children.Add(connection);
  body.Children.Add(new TextBlock{Text="Aufgabenstand und Varianten",FontWeight=FontWeights.SemiBold,Margin=new(0,15,0,4)});
  body.Children.Add(detail);
  AutomationProperties.SetName(variants,"Konkurrierende Aufgabenvarianten");
  conflictBar.Children.Add(variants);conflictBar.Children.Add(resolve);body.Children.Add(conflictBar);
  body.Children.Add(new TextBlock{Text="Lokaler Entwurf",FontWeight=FontWeights.SemiBold,Margin=new(0,12,0,0)});
  AutomationProperties.SetName(draft,"Lokaler Entwurf der fiktiven Aufgabe");
  body.Children.Add(draft);
  var controls=new WrapPanel();
  foreach(var button in new[]{offline,reload,save,peer}){button.Padding=new(9,6,9,6);controls.Children.Add(button);}
  body.Children.Add(controls);outcome.Margin=new(0,12,0,0);body.Children.Add(outcome);
  Content=new ScrollViewer{Content=body,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
  offline.Click+=(_,_)=>{
   // Reconcile transitions before acknowledging. If the last rendered state was
   // online, RefreshControls must clear the old acknowledgement first, not the new one.
   RefreshControls();
   if(!closing&&demo.Local.LastCompletedRound is not null&&!Reachable()){
    acknowledged=true;
    RefreshControls();
   }
  };
  reload.Click+=(_,_)=>Track(LoadDraft);
  save.Click+=(_,_)=>Track(SaveDraft);
  peer.Click+=(_,_)=>Track(TogglePeer);
  resolve.Click+=(_,_)=>Track(Resolve);
  variants.SelectionChanged+=(_,_)=>RefreshControls();
  Loaded+=(_,_)=>{Track(LoadDraft);timer.Start();};
  timer.Tick+=(_,_)=>{
   RefreshControls();
   if(!busy&&!closing)Track(RefreshDisplay);
  };
  Closing+=OnClosing;
  Closed+=(_,_)=>closed.TrySetResult();
  RefreshControls();
 }

 void Track(Func<Task> work){
  if(busy||closing)return;
  busy=true;
  // Do not disable or overwrite the editor merely because a status read starts.
  background=Execute(work);
 }
 async Task Execute(Func<Task> work) {
  try{await work();}
  catch(JournalConflict){outcome.Text="Der Aufgabenstand hat sich geändert. Entwurf blieb erhalten; bitte Varianten prüfen.";}
  catch(Exception e) when(e is IOException or InvalidOperationException or ArgumentException or SocketException or System.Security.Authentication.AuthenticationException or Microsoft.Data.Sqlite.SqliteException){
   outcome.Text="Testaktion nicht bestätigt ("+e.GetType().Name+").";
  }finally{busy=false;RefreshControls();}
 }
 async Task RefreshDisplay(){
  var snapshot=await Task.Run(demo.LocalState);
  detail.Text=snapshot.IsConflict
   ? "Konkurrierende Varianten: "+string.Join(" | ",snapshot.Heads.Select(h=>h.Value??"Gelöscht"))
   : snapshot.Heads.SingleOrDefault()?.Value??"Keine aktive Demoaufgabe.";
  var current=snapshot.IsConflict?snapshot.Heads.Select(h=>h.Operation).ToArray():[];
  if(!conflictHeads.SequenceEqual(current)){
   conflictHeads=current;
   variants.ItemsSource=snapshot.IsConflict?snapshot.Heads.Select(h=>new Variant(h.Operation,h.Value)).ToArray():null;
   variants.SelectedIndex=-1;
  }
  conflictBar.Visibility=snapshot.IsConflict?Visibility.Visible:Visibility.Collapsed;
 }
 async Task LoadDraft(){
  var snapshot=await Task.Run(demo.LocalState);
  editHeads=snapshot.IsConflict?null:snapshot.Heads.Select(x=>x.Operation).ToArray();
  if(!snapshot.IsConflict)draft.Text=snapshot.Heads.SingleOrDefault()?.Value??"";
  await RefreshDisplay();
 }
 async Task SaveDraft(){
  if(!CanWrite()||editHeads is null)return;
  var heads=editHeads;var value=draft.Text.Trim();
  if(value.Length is <1 or >120)throw new ArgumentException("Demoaufgabe braucht einen Titel.");
  await Task.Run(()=>demo.WriteLocal(heads,value));
  outcome.Text="Lokal gespeichert. Kein Nachweis einer vollständigen Replikation.";
  await LoadDraft();
 }
 async Task Resolve(){
  if(!CanEditSession()||variants.SelectedItem is not Variant picked||conflictHeads.Length is <2 or >Protocol.MaxParents)return;
  var parents=conflictHeads;
  await Task.Run(()=>demo.ResolveLocal(parents,picked.Value));
  editHeads=null;
  outcome.Text="Konfliktentscheidung lokal gespeichert. Zum Weiterbearbeiten den neuen Stand übernehmen.";
  await RefreshDisplay();
 }
 sealed record Variant(string Operation,string? Value){
  public override string ToString()=>(Value??"Gelöscht")+" · "+Operation[..8];
 }
 async Task TogglePeer(){
  if(demo.CounterpartOpen)await demo.StopPeer();
  else await Task.Run(demo.StartPeer);
  peer.Content=demo.CounterpartOpen?"Test-Gegenstelle schließen":"Test-Gegenstelle öffnen";
 }
 bool Reachable()=>demo.Local.LastCompletedRound?.AllConfiguredHorizonsReached==true;
 bool CanEditSession()=>!closing&&demo.Local.LastCompletedRound is not null&&(Reachable()||acknowledged);
 bool CanWrite()=>CanEditSession()&&editHeads is not null;
 void RefreshControls(){
  bool online=Reachable();
  if(wasReachable&&!online)acknowledged=false;
  wasReachable=online;
  var round=demo.Local.LastCompletedRound;
  connection.Text=closing?"Testverbindungen werden beendet …":round is null?"Startabgleich läuft …":
   online?$"Eingehenden Peer-Stand abgeglichen · {round.CompletedAt.LocalDateTime:HH:mm:ss} · Fiktive Daten":
   "Offline oder unvollständiger Abgleich · Zustand der Gegenstelle nicht vollständig bekannt.";
  offline.Visibility=round is not null&&!online?Visibility.Visible:Visibility.Collapsed;
  offline.IsEnabled=!closing&&!acknowledged;
  save.IsEnabled=!busy&&CanWrite();
  reload.IsEnabled=!busy&&!closing;
  peer.IsEnabled=!busy&&!closing;
  resolve.IsEnabled=!busy&&CanEditSession()&&conflictHeads.Length is >=2 and <=Protocol.MaxParents&&variants.SelectedItem is Variant;
 }
 void OnClosing(object? sender,CancelEventArgs e){
  if(readyToClose)return;
  e.Cancel=true;
  if(closing)return;
  closing=true;timer.Stop();RefreshControls();
  _=FinishClose();
 }
 async Task FinishClose(){
  await Task.Yield();
  try{await background;}catch(Exception error){shutdownError=error;}
  try{await demo.Close();}catch(Exception error){shutdownError??=error;}
  finally{readyToClose=true;Close();}
 }

 internal static int Run(Application app,string? result){
  PeerTrial? fixture=null;
  try{
   fixture=new PeerTrial();
   var trial=new PeerTrialWindow(fixture);
   int exit=0;
   if(result is not null){
    trial.ShowInTaskbar=false;
    app.ShutdownMode=ShutdownMode.OnExplicitShutdown;
    trial.ContentRendered+=async (_,_)=>{
     try{File.WriteAllLines(result,await trial.Smoke());}
     catch(Exception e){exit=2;File.WriteAllText(result,"FAILED: "+e);}
     finally{if(!trial.closed.Task.IsCompleted)trial.Close();await trial.closed.Task;app.Shutdown(exit);}
    };
   }
   return app.Run(trial);
  }catch(Exception e){
   if(result is not null)File.WriteAllText(result,"FAILED: "+e);
   else MessageBox.Show("Das isolierte Testfenster konnte nicht geöffnet werden.","NEOS3",MessageBoxButton.OK,MessageBoxImage.Warning);
   return 3;
  }finally{fixture?.Dispose();}
 }

 async Task<string[]> Smoke(){
  await demo.Local.FirstRound.WaitAsync(TimeSpan.FromSeconds(15));
  await Until(()=>!busy&&offline.Visibility==Visibility.Visible);
  if(save.IsEnabled)throw new InvalidOperationException("Offline-Grenze fehlt.");
  offline.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>save.IsEnabled);
  draft.Text="DEMO lokal erfasst";
  save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>!busy&&demo.LocalState().Heads.SingleOrDefault()?.Value=="DEMO lokal erfasst");
  peer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>!busy&&Reachable()&&demo.PeerState().Heads.SingleOrDefault()?.Value=="DEMO lokal erfasst");
  var old=editHeads;
  await Task.Run(()=>demo.WritePeer("DEMO neuer Remote-Stand"));
  await Until(()=>!busy&&detail.Text=="DEMO neuer Remote-Stand");
  if(editHeads!=old||draft.Text!="DEMO lokal erfasst")throw new InvalidOperationException("Remote-Refresh zerstörte Editor.");
  draft.Text="DEMO ältere Eingabe";
  save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>!busy&&outcome.Text.StartsWith("Der Aufgabenstand hat sich geändert.",StringComparison.Ordinal));
  if(draft.Text!="DEMO ältere Eingabe"||demo.LocalState().Heads.Single().Value!="DEMO neuer Remote-Stand")
   throw new InvalidOperationException("Älterer Entwurf überschreibt Remote-Stand.");
  await demo.StopPeer();
  await Until(()=>!Reachable()&&!busy&&offline.Visibility==Visibility.Visible);
  offline.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  reload.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>save.IsEnabled&&draft.Text=="DEMO neuer Remote-Stand");
  draft.Text="DEMO lokale Variante";
  save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>!busy&&demo.LocalState().Heads.Single().Value=="DEMO lokale Variante");
  await Task.Run(()=>demo.WritePeer("DEMO andere Variante"));
  peer.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>!busy&&Reachable()&&conflictHeads.Length==2);
  variants.SelectedItem=((Variant[])variants.ItemsSource).Single(v=>v.Value=="DEMO andere Variante");
  if(!resolve.IsEnabled)throw new InvalidOperationException("Konfliktentscheidung nicht verfügbar.");
  resolve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
  await Until(()=>!busy&&demo.PeerState().Heads is [{Value:"DEMO andere Variante"}]&&demo.PeerState().Heads.Length==1);
  Close();await closed.Task.WaitAsync(TimeSpan.FromSeconds(12));
  if(shutdownError is not null)throw new InvalidOperationException("Schließen nicht vollständig.",shutdownError);
  await demo.AssertStopped();
  return ["OK Peer-WPF: Offline-Bearbeitung erst nach Kenntnisnahme","OK Peer-WPF: lokale Speicherung und automatischer Nachlauf",
          "OK Peer-WPF: Remote-Update erhält Editor und verhindert Überschreiben",
          "OK Peer-WPF: ausgewählte Konfliktvariante als neue Operation repliziert",
          "OK Peer-WPF: alle Aufgaben und Ports geschlossen"];
 }
 static async Task Until(Func<bool> ready,[CallerArgumentExpression(nameof(ready))] string check=""){
  using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(18));
  try{while(!ready())await Task.Delay(50,limit.Token);}
  catch(OperationCanceledException e) when(limit.IsCancellationRequested){
   throw new TimeoutException("Bedingung im WPF-Test nicht erreicht: "+check,e);
  }
 }
}

internal sealed class PeerTrial : IDisposable {
 readonly string folder=Path.Combine(Path.GetTempPath(),"neos3-peer-wpf-"+Guid.NewGuid().ToString("N"));
 readonly ECDsa a=ECDsa.Create(ECCurve.NamedCurves.nistP256), b=ECDsa.Create(ECCurve.NamedCurves.nistP256);
 readonly X509Certificate2 aCert, bCert;
 readonly Journal aDb,bDb;
 readonly LocalPeerRuntime.Peer self,target;
 readonly Guid record=Guid.NewGuid();
 readonly object ending=new();
 LocalPeerRuntime? other;
 Task? stop;
 bool disposed;
 public LocalPeerRuntime Local {get;}
 public bool CounterpartOpen=>other is not null;

 public PeerTrial(){
  X509Certificate2? x=null,y=null;
  try{
   int[] ports=Ports();
   x=aCert=Cert();y=bCert=Cert();
   self=new(LoopbackLink.Pin(aCert),ports[0]);target=new(LoopbackLink.Pin(bCert),ports[1]);
   Directory.CreateDirectory(folder);
   var keyset=new DeviceGrant[]{new(a.ExportSubjectPublicKeyInfo(),true,true),new(b.ExportSubjectPublicKeyInfo(),true,true)};
   var network=Guid.NewGuid();
   aDb=new(Path.Combine(folder,"local.sqlite"),network,keyset);
   bDb=new(Path.Combine(folder,"counterpart.sqlite"),network,keyset);
   Local=new(self.Port,aDb,aCert,[target],TimeSpan.FromMilliseconds(170));
  }catch{
   x?.Dispose();y?.Dispose();a.Dispose();b.Dispose();
   if(Directory.Exists(folder))Directory.Delete(folder,true);
   throw;
  }
 }
 public void StartPeer(){
  if(other is not null)return;
  other=new(target.Port,bDb,bCert,[self],TimeSpan.FromMilliseconds(170));
 }
 public async Task StopPeer(){
  var runtime=other;
  if(runtime is null)return;
  try{await runtime.DisposeAsync().ConfigureAwait(false);}
  finally{other=null;}
 }
 public RecordState LocalState()=>aDb.Inspect(record);
 public RecordState PeerState()=>bDb.Inspect(record);
 public void WriteLocal(string[] parents,string text)=>aDb.Publish(a,new RecordEdit(record,parents,text));
 public void ResolveLocal(string[] parents,string? value)=>aDb.Publish(a,new RecordEdit(record,parents,value,true));
 public void WritePeer(string text)=>bDb.Publish(b,new RecordEdit(record,PeerState().Heads.Select(x=>x.Operation).ToArray(),text));
 public Task Close(){lock(ending)return stop??=CloseCore();}
 async Task CloseCore(){
  var aClose=Local.DisposeAsync().AsTask();
  var bClose=StopPeer();
  await Task.WhenAll(aClose,bClose).ConfigureAwait(false);
 }
 public async Task AssertStopped(){
  if(!Local.Completion.IsCompletedSuccessfully||other is not null)
   throw new InvalidOperationException("Peer-Aufgaben laufen weiter.");
  foreach(int port in new[]{self.Port,target.Port}){
   using var tcp=new TcpClient();
   using var limit=new CancellationTokenSource(TimeSpan.FromSeconds(3));
   try{
    await tcp.ConnectAsync(IPAddress.Loopback,port,limit.Token).ConfigureAwait(false);
    throw new InvalidOperationException("Peer-Port noch erreichbar.");
   }catch(SocketException e) when(e.SocketErrorCode==SocketError.ConnectionRefused){ }
  }
 }
 public void Dispose(){
  if(disposed)return;disposed=true;
  try{Close().GetAwaiter().GetResult();}
  finally{
   a.Dispose();b.Dispose();aCert.Dispose();bCert.Dispose();
   Directory.Delete(folder,true);
  }
 }
 internal static int[] Ports(){
  var sockets=new[]{new TcpListener(IPAddress.Loopback,0),new TcpListener(IPAddress.Loopback,0)};
  try{
   foreach(var x in sockets)x.Start();
   return sockets.Select(x=>((IPEndPoint)x.LocalEndpoint).Port).ToArray();
  }finally{foreach(var x in sockets)x.Stop();}
 }
 internal static X509Certificate2 Cert(){
  using var rsa=RSA.Create(2048);
  var req=new CertificateRequest("CN=NEOS-WPF-Loopback-Test",rsa,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
  using var cert=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-3),DateTimeOffset.UtcNow.AddHours(2));
  return X509CertificateLoader.LoadPkcs12(cert.Export(X509ContentType.Pkcs12),"",X509KeyStorageFlags.UserKeySet);
 }
}
