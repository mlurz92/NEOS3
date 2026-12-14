using System.Data;
using System.IO;
using System.Globalization;
using System.Text.Json;
using System.Windows.Threading;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Media.Animation;
using System.Windows.Data;
using Microsoft.Win32;
using Neos;
using Neos.PeerJournal;

namespace Neos.Desktop;
internal static class Launch {
 [STAThread] static int Main(string[] args){
  var app=new Application();
  if(args is ["--smoke-test",var result]&&Path.GetFileName(result)=="neos-ui-smoke.txt"){
   string temp=Path.Combine(Path.GetTempPath(),"neos3-ui-"+Guid.NewGuid().ToString("N"));
   Directory.CreateDirectory(temp);
   try{
    var synthetic=new Store(Path.Combine(temp,"neos-demo.sqlite"),"DEMO-UI");
    synthetic.Initialize();synthetic.Seed();
    var w=new MainWindow(synthetic){ShowInTaskbar=false,Left=-1600};
    w.ContentRendered+=async (_,_)=>{
     try{File.WriteAllLines(result,await w.SmokeScreens());app.Shutdown(0);}
     catch(Exception error){File.WriteAllText(result,"FAILED: "+error);app.Shutdown(2);}
    };
    return app.Run(w);
   }catch(Exception e){File.WriteAllText(result,"FAILED: "+e);return 3;}
   finally{try{Directory.Delete(temp,true);}catch(IOException){}}
  }
  if(args is ["--peer-modules-smoke",var moduleResult]&&Path.GetFileName(moduleResult)=="neos-peer-modules-smoke.txt")
   return PeerModuleShell.Smoke(app,moduleResult);
  if(args is ["--peer-demo"])return PeerTrialWindow.Run(app,null);
  if(args is ["--peer-window-smoke",var peerResult]&&Path.GetFileName(peerResult)=="neos-peer-ui-smoke.txt")
   return PeerTrialWindow.Run(app,peerResult);
#if NEOS_CIPHER
  if(args is ["--protected-peer-smoke",var protectedResult]&&Path.GetFileName(protectedResult)=="neos-protected-peer-smoke.txt")
   return ProtectedPeerStart.Smoke(app,protectedResult);
#endif
  if(args.Length>0)return 4;
#if NEOS_CIPHER
  return ProtectedPeerStart.Run(app);
#else
  try{
   string home=UserInstall.IsInstalled(AppContext.BaseDirectory,UserInstall.WindowsInstallRoot())
       ?UserInstall.WindowsStateRoot():AppContext.BaseDirectory;
   var folder=Path.Combine(home,"Testdaten");
   var config=Path.Combine(home,"clinic-demo.json");
   if(File.Exists(config)){
    using var remote=LanStore.Windows(JsonSerializer.Deserialize<LanConfig>(File.ReadAllText(config),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("Klinik-Testkonfiguration ungültig."));
    return app.Run(new MainWindow(remote));
   }else{
    var store=new Store(Path.Combine(folder,"neos-demo.sqlite"),"DEMO:"+Environment.UserName);
    store.Initialize();store.Seed();return app.Run(new MainWindow(store));
   }
  }catch(Exception e){MessageBox.Show("NEOS konnte nicht starten. Entpacken Sie das ZIP in einen beschreibbaren Ordner.\n\n"+e.Message,"NEOS · Startfehler",MessageBoxButton.OK,MessageBoxImage.Error);return 1;}
#endif
 }
}
internal sealed class MainWindow:Window {
 readonly IData store; readonly LanStore? lan; readonly RemoteView? cache; int loadSerial; bool loadingRemote; bool lastLoadOkay; readonly Grid work=new(); readonly StackPanel menu=new(); readonly TextBlock feedback=new();
 readonly Guid dragSession=Guid.NewGuid(); readonly List<Button> nav=new(); readonly Dictionary<string,Choice[]> labelCache=new(); readonly Dictionary<string,Dictionary<string,string?>> drafts=new(); readonly Dictionary<string,BatchRow[]> undo=new(); int busyEdits; DateOnly day=DateOnly.FromDateTime(DateTime.Today); string section="Übersicht";
 string period="Tag", q="", state=""; long group,ward,staff,type; bool reloading, advanced; Exception? lastPaintError;
 string? paintedSection; DispatcherOperation? pendingNavigation; int paintCount;
 static readonly string[] Modules=["Übersicht","Tagesplanung","Monatsplanung","Interventionen","Patienten","Aufklärungen","Wochenplan","Dienstplanung","Aufgaben","Auswertungen","Einstellungen"];
 static readonly string[] Symbols=["▦","▤","▥","✚","◉","✓","▧","◷","☷","▥","⚙"];
 static readonly Brush Ink=Color("#12314E"), Muted=Color("#42627B"), Deep=Color("#09253E"), Sea=Color("#115988"), Milk=Color("#EFF6FC"), Line=Color("#D4E5F4"), Paper=Brushes.White;
 static Brush Color(string s)=>(Brush)new BrushConverter().ConvertFromString(s)!;
 static Thickness Pad(double x,double y)=>new(x,y,x,y);
 static TextBlock Text(string text,double size=14,Brush? color=null,bool bold=false)=>new(){Text=text,FontSize=size,Foreground=color??Ink,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
 static Button Button(string text,Action action,bool primary=false){
  var b=new Button{Content=text,Padding=Pad(12,7),Margin=new Thickness(0,0,6,0),Foreground=primary?Paper:Ink,Background=primary?Sea:Paper,BorderBrush=Line,MinHeight=31,Cursor=Cursors.Hand};
  if(!SystemParameters.HighContrast)b.Template=StudioChrome.RoundButton;
  b.Click+=(_,_)=>action();return b;
 }
 static Border Box(UIElement child,Thickness? padding=null)=>new(){Child=child,Background=Paper,BorderBrush=Line,BorderThickness=new(1),CornerRadius=new(13),Padding=padding??new Thickness(14),Margin=new(0,0,0,10)};
 static void At(Grid g,UIElement e,int row=0,int col=0){Grid.SetRow(e,row);Grid.SetColumn(e,col);g.Children.Add(e);}
 static RowDefinition Auto()=>new(){Height=GridLength.Auto};
 static DateOnly Monday(DateOnly d)=>d.AddDays(-((int)d.DayOfWeek+6)%7);
 static string Iso(DateOnly d)=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
 readonly AuthorizedPeerData? roleData;
 bool MayCreate(string table)=>roleData?.MayCreate(table)??(cache is null||cache.MayWrite(table));
 bool MayUpdate(string table)=>roleData?.MayUpdate(table)??(cache is null||cache.MayWrite(table));
 bool MayDelete(string table)=>roleData is null&&(cache is null||cache.MayWrite(table));
 public MainWindow(IData data,Neos.PeerJournal.LocalPeerRuntime? peerRuntime=null){
  roleData=data as AuthorizedPeerData;
  if(roleData is not null){
   section=roleData.MayRead("tasks")?"Aufgaben":roleData.MayRead("patients")?"Patienten":
      roleData.Session.Has(PeerSpecial.Aggregate)?"Auswertungen":"Einstellungen";
   CommandManager.AddPreviewExecutedHandler(this,(_,e)=>{
    if(e.Command==ApplicationCommands.Copy||e.Command==ApplicationCommands.Cut)e.Handled=true;
   });
  }
  lan=data as LanStore;if(lan is not null)cache=new(lan);store=cache is not null?cache:data;Title="NEOS · Neuroradiologisches Organisations- und Ressourcen-System · TEST";Width=1390;Height=865;MinWidth=640;MinHeight=490;FontFamily=new FontFamily("Segoe UI");FontSize=14;Background=Milk;Foreground=Ink;WindowStartupLocation=WindowStartupLocation.CenterScreen;
  Icon=BitmapFrame.Create(new Uri("pack://application:,,,/NeosIcon.ico"));
  UseLayoutRounding=true;SnapsToDevicePixels=true;
  var root=new Grid();root.RowDefinitions.Add(new(){Height=new GridLength(89)});root.RowDefinitions.Add(new());root.ColumnDefinitions.Add(new(){Width=new GridLength(186)});root.ColumnDefinitions.Add(new());
  var header=new Grid{Background=new LinearGradientBrush(System.Windows.Media.Color.FromRgb(241,249,255),System.Windows.Media.Color.FromRgb(12,70,113),0)};
  header.ColumnDefinitions.Add(new(){Width=new GridLength(192)});header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=new GridLength(220)});
  if(Artwork("logo.png",144,68) is Image logo)At(header,logo);else At(header,new Border{Child=Text("NEOS",40,Deep,true),Padding=new(20,0,0,0)});
  var title=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  title.Children.Add(Text("Neuroradiologisches Organisations- und Ressourcen-System",17,Deep,true));
  title.Children.Add(Text("Klinik für Neuroradiologie  |  Klinikum St. Georg Leipzig",13,Deep));At(header,title,0,1);
  if(Artwork("header.png",150,86) is Image brain){brain.Opacity=.35;brain.HorizontalAlignment=HorizontalAlignment.Right;brain.Margin=new(0,0,35,0);At(header,brain,0,1);}
  var who=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,8,0)};
  who.Children.Add(Text(DateTime.Today.ToString("ddd, dd.MM.yyyy",CultureInfo.GetCultureInfo("de-DE")),13,Paper,true));
  who.Children.Add(Text((data is PeerModuleData or AuthorizedPeerData)?"PEER-MODULTEST · FIKTIVE DATEN":lan is not null?"KLINIKNETZ-TEST · FIKTIVE DATEN":"EINZELPLATZ · FIKTIVE DATEN",11,Paper,true));
  var peerStatus=Text("",11,Paper);
  if(peerRuntime is not null){who.Children.Add(peerStatus);AutomationProperties.SetLiveSetting(peerStatus,AutomationLiveSetting.Polite);}
  At(header,who,0,2);
  At(root,header);Grid.SetColumnSpan(header,2);
  var rail=new DockPanel{Background=new LinearGradientBrush(System.Windows.Media.Color.FromRgb(10,37,62),System.Windows.Media.Color.FromRgb(12,56,85),90),LastChildFill=true};
  if(Artwork("sidebar.png",136,136) is Image side){side.Opacity=.55;side.Margin=new(12);DockPanel.SetDock(side,Dock.Bottom);rail.Children.Add(side);}
  menu.Margin=new(9,12,9,10);rail.Children.Add(new ScrollViewer{Content=menu,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});At(root,rail,1,0);
  for(int i=0;i<Modules.Length;i++){
   string m=Modules[i];
   var b=new Button{Template=StudioChrome.NavigationButton,Background=Deep,Foreground=Paper,BorderBrush=Brushes.Transparent,
    HorizontalContentAlignment=HorizontalAlignment.Left,Padding=Pad(9,8),Margin=new(0,0,0,4),MinHeight=36,Cursor=Cursors.Hand};
   var label=new TextBlock{Text=Symbols[i]+"     "+m,TextTrimming=TextTrimming.CharacterEllipsis};
   label.SetBinding(TextBlock.ForegroundProperty,new Binding(nameof(Control.Foreground)){Source=b});
   b.Content=label;b.Click+=(_,_)=>Navigate(m);
   AutomationProperties.SetName(b,m);nav.Add(b);menu.Children.Add(b);
  }
  UpdateNavigation();
  work.Margin=new Thickness(22,16,22,12);work.ClipToBounds=true;work.RowDefinitions.Add(Auto());work.RowDefinitions.Add(Auto());work.RowDefinitions.Add(new());work.RowDefinitions.Add(Auto());At(root,work,1,1);Content=root;
  void Fit(){
   bool narrow=ActualWidth<940;
   var width=new GridLength(narrow?62:186);if(root.ColumnDefinitions[0].Width!=width)root.ColumnDefinitions[0].Width=width;
   for(int j=0;j<nav.Count;j++){
    if(nav[j].Content is TextBlock label)label.Text=narrow?Symbols[j]:Symbols[j]+"     "+Modules[j];
    nav[j].HorizontalContentAlignment=narrow?HorizontalAlignment.Center:HorizontalAlignment.Left;nav[j].ToolTip=Modules[j];
   }
   header.ColumnDefinitions[0].Width=new GridLength(narrow?122:192);
   header.ColumnDefinitions[2].Width=new GridLength(narrow?155:220);
   if(header.Children.OfType<Image>().FirstOrDefault() is Image logoFit)logoFit.MaxWidth=narrow?106:144;
  }
  SizeChanged+=(_,_)=>Fit();Loaded+=(_,_)=>Fit();
  Closing+=(_,e)=>{
   if(busyEdits>0){e.Cancel=true;feedback.Text="Eine Änderung wartet noch auf Speicherbestätigung.";return;}
   if(drafts.Count>0&&MessageBox.Show("Nicht vollständig eingegebene Tabellenzeilen verwerfen?","NEOS",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)e.Cancel=true;
  };
  KeyDown+=(_,e)=>{if(e.Key==Key.F5){
   e.Handled=true;
   if(busyEdits>0||FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject)?.IsEditing==true){
    feedback.Text="Vor der Aktualisierung Eingabe mit Enter abschließen oder mit Esc verwerfen.";return;
   }
   Render();
  }};Render();
  if(peerRuntime is not null&&(data is PeerModuleData or AuthorizedPeerData)){
   Func<long> revision=data is PeerModuleData peerData?peerData.Revision:((AuthorizedPeerData)data).Revision;
   var peerTimer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
   bool peerChecking=false, peerClosed=false;long? peerSeen=null;
   void ShowPeerStatus(){
    var round=peerRuntime.LastCompletedRound;
    string status=round is null?"Startabgleich läuft …":round.AllConfiguredHorizonsReached
     ? "Eingehenden Peer-Stand abgeglichen" : "Offline oder nur teilweise abgeglichen";
    if(peerStatus.Text!=status)peerStatus.Text=status;
   }
   ShowPeerStatus();
   peerTimer.Tick+=async (_,_)=>{
    ShowPeerStatus();
    if(peerChecking||!CanPoll())return;
    peerChecking=true;
    try{
     long v=await Task.Run(revision);
     if(!peerClosed&&CanPoll()&&v!=peerSeen){peerSeen=v;Render();}
    }catch(Exception){if(!peerClosed)feedback.Text="Peer-Stand konnte nicht geprüft werden.";}
    finally{peerChecking=false;}
   };
   peerTimer.Start();Closed+=(_,_)=>{peerClosed=true;peerTimer.Stop();};
  }
  if(lan is LanStore remote){
   var polling=new DispatcherTimer{Interval=TimeSpan.FromSeconds(8)};bool checking=false;long? seen=null;
   polling.Tick+=async (_,_)=>{
    if(checking || !CanPoll())return;
    checking=true;
    try{long version=await Task.Run(remote.Version);if(CanPoll()&&(!lastLoadOkay||!seen.HasValue||version!=seen.Value)){seen=version;Render();}}
    catch(Exception){feedback.Text="Testserver nicht erreichbar · keine automatische Aktualisierung.";}
    finally{checking=false;}
   };
   polling.Start();Closed+=(_,_)=>polling.Stop();
  }
 }
 bool CanPoll()=>IsActive&&busyEdits==0&&!loadingRemote&&pendingNavigation is null
   &&Keyboard.FocusedElement is not (TextBox or ComboBox or DatePicker)
   &&FindAncestor<DataGridCell>(Keyboard.FocusedElement as DependencyObject)?.IsEditing!=true;
 void UpdateNavigation(){
  for(int i=0;i<nav.Count;i++){
   bool active=Modules[i]==section;
   nav[i].Background=SystemParameters.HighContrast?(active?SystemColors.HighlightBrush:SystemColors.WindowBrush):(active?Sea:Deep);
   nav[i].Foreground=SystemParameters.HighContrast?(active?SystemColors.HighlightTextBrush:SystemColors.WindowTextBrush):Paper;
   nav[i].FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;
  }
 }
 void Navigate(string target,DateOnly? selectedDay=null){
  if(busyEdits>0){feedback.Text="Eine Änderung wartet noch auf Speicherbestätigung.";return;}
  if(target==section&&!selectedDay.HasValue)return;
  if(selectedDay.HasValue)day=selectedDay.Value;
  section=target;q=state="";group=ward=staff=type=0;period="Tag";
  UpdateNavigation();
  if(lan is not null){
   // Do not display another module's dataset under the newly selected navigation entry.
   work.Children.Clear();
   At(work,Text(section,33,Ink,true));At(work,feedback,3);
   feedback.Text="Aktueller Stand wird vom Klinik-Testserver geladen …";
   Render();return;
  }
  // Give WPF time to show the selected navigation entry and coalesce queued clicks.
  pendingNavigation??=Dispatcher.InvokeAsync(()=>{
   pendingNavigation=null;Paint();
  },DispatcherPriority.Background);
 }
 internal async Task CheckRoleScreens(){
  if(roleData is null||section!="Aufgaben")throw new InvalidOperationException("Aufgabenkonto öffnet nicht den erlaubten Bereich.");
  if(ParentOrChild<DataGrid>(work) is not DataGrid tasks||tasks.ClipboardCopyMode!=DataGridClipboardCopyMode.None)
   throw new InvalidOperationException("Aufgabentabelle fehlt oder erlaubt Zwischenablage.");
  Navigate("Patienten");
  await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ContextIdle);
  if(paintedSection!="Patienten"||ParentOrChild<DataGrid>(work) is not null)
   throw new InvalidOperationException("Patientenbereich zeigt eine Tabelle trotz fehlender Berechtigung.");
  Navigate("Auswertungen");
  await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ContextIdle);
  if(paintedSection!="Auswertungen"||ParentOrChild<DataGrid>(work)?.ItemsSource is not DataView aggregates||
     aggregates.Table?.Columns.Cast<DataColumn>().Select(c=>c.ColumnName)
      .SequenceEqual(new[]{"Zeitraum","Interventionen","Materialeinheiten"})!=true)
   throw new InvalidOperationException("Auswertungsansicht zeigt nicht ausschließlich Jahresaggregate.");
 }
 internal async Task<string[]> SmokeScreens(){
  var report=new List<string>();
  foreach(var b in nav){
   b.ApplyTemplate();
   if(b.Template.FindName("NavigationChrome",b) is not Border frame || frame.Background is not SolidColorBrush fill
      || b.Content is not TextBlock label || label.Foreground is not SolidColorBrush ink)
     throw new InvalidOperationException("Navigationsfarben werden nicht nativ gerendert.");
   if(!SystemParameters.HighContrast&&Contrast(fill.Color,ink.Color)<4.5)
     throw new InvalidOperationException("Navigationskontrast ist zu gering.");
  }
  report.Add("OK Seitenleiste: explizite Beschriftungen und Kontrast beim Erststart");
  foreach(string target in Modules){
   Navigate(target);await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ContextIdle);
   if(lastPaintError is not null)throw new InvalidOperationException(target,lastPaintError);
   if(paintedSection!=target||work.Children.Count<3)throw new InvalidOperationException(target+" ohne Ansicht.");
   report.Add("OK WPF: "+target);
  }
  var before=paintCount;
  Navigate("Patienten");Navigate("Tagesplanung");Navigate("Aufgaben");
  await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ContextIdle);
  if(paintCount!=before+1||paintedSection!="Aufgaben"||lastPaintError is not null)
   throw new InvalidOperationException("Modulwechsel wurden nicht zusammengefasst.");
  Navigate("Aufgaben");
  await Dispatcher.InvokeAsync(UpdateLayout,DispatcherPriority.ContextIdle);
  if(paintCount!=before+1)throw new InvalidOperationException("Erneuter Klick hat das Modul neu aufgebaut.");
  busyEdits++;
  try{Navigate("Patienten");if(section!="Aufgaben"||pendingNavigation is not null)
      throw new InvalidOperationException("Modulwechsel während unverbindlicher Speicherung.");}
  finally{busyEdits--;}
  report.Add("OK Navigation: letzter Wechsel, derselbe Menüpunkt, laufende Speicherung");
  return report.ToArray();
 }
 static double Contrast(System.Windows.Media.Color a,System.Windows.Media.Color b){
  static double Linear(byte v){double s=v/255.0;return s<=.04045?s/12.92:Math.Pow((s+.055)/1.055,2.4);}
  static double L(System.Windows.Media.Color c)=>.2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
  double x=L(a),y=L(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);
 }
 static Image? Artwork(string file,double w,double h) {
  string path=Path.Combine(AppContext.BaseDirectory,"Brand",file);
  if(!File.Exists(path))return null;
  try{
   var img=new BitmapImage();
   img.BeginInit();img.CacheOption=BitmapCacheOption.OnLoad;img.UriSource=new Uri(path);img.DecodePixelWidth=(int)Math.Ceiling(w*2);img.EndInit();img.Freeze();
   return new Image{Source=img,Width=w,Height=h,Stretch=Stretch.Uniform,IsHitTestVisible=false};
  }catch{return null;}
 }
 void Render(){
  if(lan is null){pendingNavigation?.Abort();pendingNavigation=null;Paint();return;}
  loadSerial++;
  if(!loadingRemote)_=LoadAndPaint();
 }
 async Task LoadAndPaint(){
  if(lan is null||cache is null)return;
  loadingRemote=true;
  work.IsEnabled=false;
  try{
   while(true){
    int ticket=loadSerial;
    var plan=PlanReads();
    if(!work.Children.Contains(feedback))At(work,feedback,3);
    feedback.Text="Aktueller Stand wird vom Klinik-Testserver geladen …";
    try{
     var snapshot=await Task.Run(()=>RemoteView.Load(lan,plan.Keys,plan.Day,plan.Research));
     if(ticket!=loadSerial)continue;
     cache.Set(snapshot);lastLoadOkay=true;Paint();
    }catch(Exception e){
     if(ticket!=loadSerial)continue;
     lastLoadOkay=false;paintedSection=null;work.Children.Clear();
     At(work,Text(section+" konnte nicht geladen werden. Keine veralteten Daten werden angezeigt. F5 versucht erneut.\n"+e.Message,15,Ink),2);
     At(work,feedback,3);feedback.Text="Kliniknetz-Test · Ansicht nicht aktualisiert";
    }
    break;
   }
  } finally {work.IsEnabled=true;loadingRemote=false;}
 }
 (ReadKey[] Keys,DateOnly? Day,bool Research) PlanReads(){
  HashSet<ReadKey> keys=[];
  void Add(string table,DateOnly? a=null,DateOnly? b=null, bool related=true){
   keys.Add(new(table,a,b));
   if(related)foreach(var e in Model.Get(table).Fields.Where(f=>f.Kind==Kind.Link)){
    keys.Add(new(e.Extra));if(e.Extra=="cases")keys.Add(new("patients"));
   }
  }
  switch(section){
   case "Übersicht": Add("appointments",day,day);Add("consents",day,day);Add("patients");break;
   case "Tagesplanung": {var span=Range();Add("appointments",span.Item1,span.Item2);Add("patients");break;}
   case "Monatsplanung": {var first=new DateOnly(day.Year,day.Month,1);Add("appointments",first,first.AddMonths(1).AddDays(-1));Add("patients");break;}
   case "Interventionen": foreach(var t in new[]{"interventions","intervention_types","participation","materials"})Add(t);break;
   case "Patienten": Add("patients");Add("cases");break;
   case "Aufklärungen": Add("consents",day,day);break;
   case "Wochenplan": Add("week_rows",Monday(day),Monday(day));Add("templates");break;
   case "Dienstplanung": Add("shifts",Monday(day),Monday(day).AddDays(6));break;
   case "Aufgaben": Add("tasks");break;
   case "Auswertungen": Add("queries");break;
   case "Einstellungen": foreach(var t in new[]{"areas","wards","staff","types","roles","makers","device_categories","devices","templates"})Add(t);break;
  }
  if(section is "Übersicht" or "Tagesplanung" or "Monatsplanung")Add("wards");
  return (keys.ToArray(),section=="Übersicht"?day:null,section=="Auswertungen");
 }
 void Paint(){
  if(reloading)return;reloading=true;lastPaintError=null;paintCount++;
   bool changingModule=paintedSection is not null&&paintedSection!=section;
  try{
   UpdateNavigation();
   labelCache.Clear();work.Children.Clear();var top=new StackPanel{Margin=new(0,0,0,11)};
   top.Children.Add(Text("NEOS    /    KLINIKORGANISATION",11,Sea,true));top.Children.Add(Text(section,33,Ink,true));At(work,top);
   bool dated=section is "Übersicht" or "Tagesplanung" or "Monatsplanung" or "Wochenplan" or "Dienstplanung" or "Aufklärungen";
   var tb=new WrapPanel{Margin=new(0,0,0,5)};
   if(dated){
    string motion=section=="Monatsplanung"?"Monat":section is "Wochenplan" or "Dienstplanung"?"Woche":section=="Tagesplanung"?period:"Tag";
    void Advance(int dir){day=PlanningCalendar.Move(day,motion,dir);Render();}
    tb.Children.Add(Button("‹",()=>Advance(-1)));tb.Children.Add(Button("Heute",()=>{day=DateOnly.FromDateTime(DateTime.Today);Render();}));tb.Children.Add(Button("›",()=>Advance(1)));
    var dp=new DatePicker{SelectedDate=day.ToDateTime(TimeOnly.MinValue),Width=130,Margin=new(0,0,12,0)};
    dp.SelectedDateChanged+=(_,_)=>{if(dp.SelectedDate is DateTime d){day=DateOnly.FromDateTime(d);Render();}};AutomationProperties.SetName(dp,"Planungsdatum");tb.Children.Add(dp);
   }
   if(section=="Tagesplanung")foreach(var p in new[]{"Tag","Woche","Monat"})tb.Children.Add(Button(p,()=>{period=p;Render();},period==p));
   var planner=section is "Übersicht" or "Tagesplanung" or "Monatsplanung";
   var toolStack=new StackPanel();
   toolStack.Children.Add(tb);
   if(planner){
    var search=new TextBox{Width=195,Text=q,VerticalContentAlignment=VerticalAlignment.Center,Padding=Pad(8,4),Margin=new(12,0,6,0),MinHeight=33};
    AutomationProperties.SetName(search,"Suche nach Patientenname oder Fallnummer");search.ToolTip="Patient oder Fallnummer · Enter sucht";tb.Children.Add(search);
    var all=new WrapPanel{Margin=new(0,8,0,0)};
    ComboBox Combo(string table,string title,long sel){
     var values=new[]{new Choice(0,"Alle")}.Concat(store.Read(table).Rows.Cast<DataRow>().Select(x=>new Choice(Convert.ToInt64(x["id"]),x["name"].ToString()!))).ToArray();
     var c=new ComboBox{Width=145,Margin=new(0,3,14,3),ItemsSource=values,DisplayMemberPath="Label",SelectedValuePath="Key",SelectedValue=sel};
     AutomationProperties.SetName(c,title);var cell=new StackPanel();cell.Children.Add(Text(title,11,Muted,true));cell.Children.Add(c);all.Children.Add(cell);return c;
    }
    var ga=Combo("areas","Arbeitsbereich",group);var wa=Combo("wards","Station",ward);
    var sa=Combo("staff","Personal",staff);var ta=Combo("types","Untersuchung / Intervention",type);
    var st=new ComboBox{Width=126,Margin=new(0,3,8,3),ItemsSource=new[]{"Alle","Geplant","Bestätigt","Laufend","Abgeschlossen","Abgesagt"},SelectedValue=state==""?"Alle":state};
    var sl=new StackPanel();sl.Children.Add(Text("Status",11,Muted,true));sl.Children.Add(st);all.Children.Add(sl);AutomationProperties.SetName(st,"Status");
    void Apply(){
     q=search.Text;group=(long?)ga.SelectedValue??0;ward=(long?)wa.SelectedValue??0;staff=(long?)sa.SelectedValue??0;type=(long?)ta.SelectedValue??0;
     state=st.SelectedValue?.ToString()??"";if(state=="Alle")state="";Render();
    }
    search.KeyDown+=(_,e)=>{if(e.Key==Key.Enter){e.Handled=true;Apply();}};
    var count=new[]{group,ward,staff,type}.Count(x=>x!=0)+(state!=""?1:0);
    tb.Children.Add(Button("Suchen",Apply));
    var filter=Button(count>0?$"Filter · {count}":"Filter",()=>{advanced=!advanced;all.Visibility=advanced?Visibility.Visible:Visibility.Collapsed;});
    AutomationProperties.SetHelpText(filter,"Erweiterte Planungsfilter anzeigen oder ausblenden");tb.Children.Add(filter);
    all.Children.Add(Button("Anwenden",Apply,true));all.Children.Add(Button("Zurücksetzen",()=>{q=state="";group=ward=type=staff=0;Render();}));
    all.Visibility=advanced?Visibility.Visible:Visibility.Collapsed;toolStack.Children.Add(all);
   }
   if(tb.Children.Count>0)At(work,Box(toolStack,Pad(10,8)),1);
   UIElement view=section switch {
    "Übersicht"=>Overview(),
    "Tagesplanung"=>Planning(),
    "Monatsplanung"=>Month(),
    "Interventionen"=>Tabs(["interventions","intervention_types","participation","materials"]),
    "Patienten"=>Tabs(["patients","cases"]),
    "Aufklärungen"=>Records("consents",day,day),
    "Wochenplan"=>Week(),
    "Dienstplanung"=>Records("shifts",Monday(day),Monday(day).AddDays(6)),
    "Aufgaben"=>Records("tasks"),
    "Auswertungen"=>Analytics(),
    "Einstellungen"=>Settings(),
    _=>new Border()
   };
   At(work,view,2);
   if(changingModule&&IsLoaded&&SystemParameters.ClientAreaAnimation&&!SystemParameters.HighContrast&&view is FrameworkElement f){
    var motion=new TranslateTransform();
    var interval=TimeSpan.FromMilliseconds(145);
    f.RenderTransform=motion;
    motion.BeginAnimation(TranslateTransform.YProperty,new DoubleAnimation(5,0,interval){
     EasingFunction=new QuadraticEase{EasingMode=EasingMode.EaseOut},FillBehavior=FillBehavior.Stop
    });
    top.BeginAnimation(OpacityProperty,new DoubleAnimation(.65,1,interval){FillBehavior=FillBehavior.Stop});
   }
   feedback.Margin=new(0,8,0,0);feedback.Foreground=Muted;feedback.FontSize=12;
   feedback.Text=lan is not null?"Kliniknetz-Test  ·  Fiktive Daten  ·  F5 aktualisiert":"Lokaler Testbetrieb   ·   F5 aktualisiert   ·   Keine Verbindung zu Servern";
   At(work,feedback,3);paintedSection=section;
  }catch(Exception e){lastPaintError=e;paintedSection=null;work.Children.Clear();At(work,Text(section,33,Ink,true));At(work,Text(e.Message,15,Ink),2);}
  finally{reloading=false;}
 }
 void Run(Action a){
  try{a();}catch(Exception e){MessageBox.Show(e is Conflict?e.Message:"Änderung nicht durchgeführt.\n"+e.Message,"NEOS",MessageBoxButton.OK,MessageBoxImage.Warning);}
 }
 (DateOnly,DateOnly) Range()=>period switch{"Woche"=>(Monday(day),Monday(day).AddDays(6)),"Monat"=>(new(day.Year,day.Month,1),new(day.Year,day.Month,DateTime.DaysInMonth(day.Year,day.Month))),_=>(day,day)};
 UIElement Planning(){var (l,r)=Range();return Records("appointments",l,r,FilterAppointments(l,r));}
 DataTable FilterAppointments(DateOnly start,DateOnly end)=>
   PlanningCalendar.Filter(store.Read("appointments",start,end),store.Read("cases"),store.Read("patients"),new(q,group,state,ward,staff,type));
 UIElement Overview(){
  var stack=new StackPanel();
  var data=FilterAppointments(day,day);
  var warning=store.Overlaps(day).Rows.Count;stack.Children.Add(Box(Text(warning==0?"Keine zeitlichen Überschneidungen erkannt.":$"{warning} zeitliche Überschneidung(en) bei Personal oder Arbeitsbereich.",13,warning==0?Muted:Color("#9C3426"))));
  var byArea=data.Rows.Cast<DataRow>().ToLookup(r=>Convert.ToInt64(r["area_id"]));
  var panels=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
  foreach(DataRow a in store.Read("areas").Rows){
   if(group!=0&&group!=Convert.ToInt64(a["id"]))continue;
   var table=data.Clone();foreach(DataRow r in byArea[Convert.ToInt64(a["id"])])table.ImportRow(r);
   var p=new DockPanel();var h=Text(a["name"].ToString()!,17,Sea,true);h.Margin=new(0,0,0,8);DockPanel.SetDock(h,Dock.Top);p.Children.Add(h);
   p.Children.Add(Records("appointments",day,day,table,compact:true,defaults:new(){{"area_id",a["id"].ToString()}}));
   var b=Box(p,Pad(9,8));b.Margin=new(0,0,10,10);b.Height=215;
   if(MayUpdate("appointments"))AllowMove(b,day,Convert.ToInt64(a["id"]),a["name"].ToString()!);
   panels.Children.Add(b);
  }
  stack.Children.Add(panels);var consent=Records("consents",day,day,compact:true);var c=new DockPanel();var lab=Text("Aufklärungen",17,Sea,true);DockPanel.SetDock(lab,Dock.Top);c.Children.Add(lab);c.Children.Add(consent);var cb=Box(c);cb.Height=225;stack.Children.Add(cb);
  return new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
 }
 UIElement Month(){
  var start=new DateOnly(day.Year,day.Month,1);var last=start.AddMonths(1).AddDays(-1);
  var data=FilterAppointments(start,last).Rows.Cast<DataRow>().ToLookup(r=>Convert.ToString(r["day"]));
  var area=store.Read("areas").Rows.Cast<DataRow>().ToDictionary(x=>Convert.ToInt64(x["id"]),x=>x["name"].ToString());
  var person=store.Read("staff").Rows.Cast<DataRow>().ToDictionary(x=>Convert.ToInt64(x["id"]),x=>x["name"].ToString());
  bool write=MayUpdate("appointments");
  var sheet=Model.Get("appointments");
  var g=new Grid();for(int i=0;i<7;i++)g.ColumnDefinitions.Add(new());
  g.RowDefinitions.Add(Auto());for(int i=0;i<6;i++)g.RowDefinitions.Add(new(){MinHeight=101});
  string[] names=["Montag","Dienstag","Mittwoch","Donnerstag","Freitag","Samstag","Sonntag"];
  for(int i=0;i<7;i++)At(g,new Border{Child=Text(names[i],12,Sea,true),Padding=new(7)},0,i);
  for(int i=0;i<42;i++){
   var x=Monday(start).AddDays(i);var items=data[Iso(x)].ToArray();var p=new StackPanel();
   void OpenDay()=>Navigate("Tagesplanung",x);
   var date=Button(x.ToString("dd.MM.")+"  ·  "+items.Length,OpenDay,x==day);date.Margin=new(0,0,0,4);date.Padding=Pad(5,2);
   AutomationProperties.SetName(date,$"{x:dd.MM.yyyy}, {items.Length} geplante Termine");p.Children.Add(date);
   if(PlanningCalendar.HolidayLeipzig(x) is string holiday)p.Children.Add(Text(holiday,11,Color("#853848"),true));
   foreach(var r in items.Take(3)){
    string areaName=area.GetValueOrDefault(Convert.ToInt64(r["area_id"]))??"";
    string staffName=r.IsNull("staff_id")?"":person.GetValueOrDefault(Convert.ToInt64(r["staff_id"]))??"";
    var a=Button(r["start"]+" · "+areaName,()=>{if(write){if(Edit(sheet,r,null,x))Render();}else OpenDay();});
    a.Margin=new(0,1,0,1);a.Padding=Pad(4,2);a.HorizontalContentAlignment=HorizontalAlignment.Left;a.MinHeight=20;a.FontSize=11;
    a.Background=Equals(r["status"],"Laufend")?Color("#FBE8C7"):Equals(r["status"],"Abgesagt")?Color("#FCE2E4"):Color("#E8F4FC");
    a.ToolTip=r["start"]+" · "+areaName+" · "+r["status"]+(staffName==""?"":" · "+staffName);
    AutomationProperties.SetName(a,a.ToolTip.ToString());
    if(write)BeginMove(a,()=>r);
    p.Children.Add(a);
   }
   if(items.Length>3)p.Children.Add(Button("+ "+(items.Length-3)+" weitere",OpenDay));
   var tile=new Border{Child=p,Padding=Pad(5,4),Margin=new(2),BorderBrush=Line,BorderThickness=new(1),CornerRadius=new(8),Background=x.Month!=day.Month?Milk:x.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday?Color("#EAF3FA"):Paper};
   if(MayCreate("appointments")){
    var menu=new ContextMenu();var n=new MenuItem{Header="Neuer Termin an diesem Tag"};
    n.Click+=(_,_)=>{if(Edit(sheet,null,null,x))Render();};menu.Items.Add(n);tile.ContextMenu=menu;
   }
   if(write)AllowMove(tile,x,null,null);
   At(g,tile,1+i/7,i%7);
  }
  return new ScrollViewer{Content=g,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Stretch};
 }
 UIElement Week(){
  var mon=Monday(day);var current=Records("week_rows",mon,mon,defaults:new(){{"monday",Iso(mon)},{"position",(store.Read("week_rows",mon,mon).Rows.Cast<DataRow>().Select(r=>Convert.ToInt64(r["position"])).DefaultIfEmpty(0).Max()+1).ToString()}});
  var host=new DockPanel();var bar=new WrapPanel{Margin=new(0,0,0,8)};DockPanel.SetDock(bar,Dock.Top);
  bar.Children.Add(Text($"KW {ISOWeek.GetWeekOfYear(mon.ToDateTime(TimeOnly.MinValue)):00}/{ISOWeek.GetYear(mon.ToDateTime(TimeOnly.MinValue))}    ",15,Sea,true));
  var t=new ComboBox{ItemsSource=store.Read("templates").Rows.Cast<DataRow>().Select(r=>r["name"].ToString()).Distinct().ToArray(),MinWidth=160,Margin=new(5,0,8,0),SelectedIndex=0};AutomationProperties.SetName(t,"Wochenplanvorlage");bar.Children.Add(t);
  if(roleData is null&&(cache is null||cache.MayWrite("week_rows"))){
   var copy=Button("Vorlage übernehmen",()=>{});
   copy.Click+=async (_,_)=>{
    if(t.SelectedItem is not string name){feedback.Text="Keine Vorlage ausgewählt.";return;}
    copy.IsEnabled=false;
    try{await Task.Run(()=>store.CopyWeek(mon,name));Render();}catch(Exception e){feedback.Text=e.Message;}
    finally{copy.IsEnabled=true;}
   };
   bar.Children.Add(copy);
  }
  host.Children.Add(bar);host.Children.Add(current);return host;
 }
 UIElement Tabs(string[] tables) {
  var tabs=new TabControl{Background=Milk,BorderThickness=new(0),Padding=new(0,8,0,0)};
  foreach(var id in tables){var tab=new TabItem{Header=Model.Get(id).Label,Tag=id};tabs.Items.Add(tab);}
  void Fill(){if(tabs.SelectedItem is TabItem t&&t.Tag is string id)t.Content=Records(id,refresh:()=>Fill());}
  tabs.SelectionChanged+=(sender,e)=>{if(e.Source==tabs)Fill();};
  tabs.SelectedIndex=0;
  if(tabs.SelectedItem is TabItem { Content: null })Fill();
  return tabs;
 }
 UIElement Records(string name,DateOnly? from=null,DateOnly? to=null,DataTable? table=null,bool compact=false,Dictionary<string,string?>? defaults=null,Action? refresh=null){
  if(roleData?.MayRead(name)==false||cache?.Denied(name,from,to)==true)return Box(Text("Diese Ansicht ist für das aktuelle Testkonto nicht freigegeben.",13,Muted));
  var sheet=Model.Get(name);table??=store.Read(name,from,to);
  bool create=MayCreate(name),write=MayUpdate(name),delete=MayDelete(name);
  if(!write&&!create)return MakeGrid(table,sheet,compact);
  var shown=new DataTable();foreach(DataColumn col in table.Columns)shown.Columns.Add(col.ColumnName,typeof(object));
  foreach(DataRow row in table.Rows)shown.Rows.Add(row.ItemArray);
  string draftKey=string.Join("|",name,from?.ToString("O"),to?.ToString("O"),defaults?.GetValueOrDefault("area_id"));
  DataRow? draft=null;
  var panel=new DockPanel();var controls=new WrapPanel{Margin=new(0,0,0,8)};DockPanel.SetDock(controls,Dock.Top);
  var grid=MakeGrid(shown,sheet,compact,true);
  bool pending=false;
  async Task PasteBlock(){
   if(!MayUpdate(name)||pending||grid.CurrentItem is not DataRowView selected||grid.CurrentColumn is not FieldColumn selectedColumn)return;
   try{
    if(grid.CurrentCell.IsValid&&FindAncestor<DataGridCell>(Keyboard.FocusedElement as DependencyObject)?.IsEditing==true){feedback.Text="Zellbearbeitung zuerst abschließen.";return;}
    if(!Clipboard.ContainsText())throw new ArgumentException("Keine tabellarischen Daten in der Zwischenablage.");
    var displayed=grid.Items.Cast<object>().OfType<DataRowView>().ToList();
    int at=displayed.IndexOf(selected);
    if(at<0)throw new ArgumentException("Bitte zuerst eine gespeicherte Zielzelle markieren.");
    var cols=grid.Columns.OfType<FieldColumn>().Where(c=>c.Visibility==Visibility.Visible&&c.DisplayIndex>=selectedColumn.DisplayIndex).OrderBy(c=>c.DisplayIndex).Select(c=>c.Field).ToArray();
    var changes=TableBatch.Plan(sheet,displayed.Skip(at).Select(r=>r.Row).ToArray(),cols,Clipboard.GetText());
    if(changes.Apply.Length==0){feedback.Text="Keine Werte geändert.";return;}
    if(MessageBox.Show($"{changes.Apply.Length} gespeicherte Zeile(n) als gemeinsamen Block ändern?","NEOS · Einfügen",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
    pending=true;busyEdits++;grid.IsEnabled=false;feedback.Text="Einfügeblock wird atomar gespeichert …";
    try{
     var count=await Task.Run(()=>store.SaveBatch(name,changes.Apply));undo[draftKey]=changes.Undo;
     Refresh();feedback.Text=$"{count} Zeile(n) bestätigt. Strg+Z widerruft diesen Block, sofern niemand eine betroffene Zeile geändert hat.";
    }finally{grid.IsEnabled=true;busyEdits--;pending=false;}
   }catch(Exception e){feedback.Text="Kein Einfügeblock bestätigt. "+e.Message;}
  }
  async Task UndoBlock(){
   if(!MayUpdate(name)||pending||!undo.TryGetValue(draftKey,out var values)){feedback.Text="Kein bestätigter Block zum Rückgängigmachen.";return;}
   if(MessageBox.Show("Den zuletzt bestätigten Einfügeblock zurücknehmen?","NEOS · Rückgängig",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
   pending=true;busyEdits++;grid.IsEnabled=false;
   try{await Task.Run(()=>store.SaveBatch(name,values));undo.Remove(draftKey);Refresh();feedback.Text="Einfügeblock zurückgenommen.";}
   catch(Exception e){if(e is Conflict)undo.Remove(draftKey);feedback.Text="Nichts zurückgenommen. "+e.Message;}
   finally{grid.IsEnabled=true;busyEdits--;pending=false;}
  }
  void Refresh(){if(!grid.IsLoaded)return;if(cache is not null||refresh is null)Render();else {labelCache.Clear();refresh();}}
  DataRowView? Current()=>grid.CurrentItem as DataRowView??grid.SelectedItem as DataRowView;
  void InsertDraft(Dictionary<string,string?> values,bool focus) {
   if(draft is null){draft=shown.NewRow();draft["id"]=0L;draft["rev"]=0L;shown.Rows.Add(draft);}
   foreach(var f in sheet.Fields)if(shown.Columns.Contains(f.Key))
    draft[f.Key]=f.Kind==Kind.Link&&long.TryParse(values.GetValueOrDefault(f.Key),out var n)?(object)n:(object?)values.GetValueOrDefault(f.Key)??DBNull.Value;
   drafts[draftKey]=new(values);
   if(!focus)return;
   var item=shown.DefaultView.Cast<DataRowView>().FirstOrDefault(v=>ReferenceEquals(v.Row,draft));
   if(item is not null){
    var fieldKey=sheet.Fields.FirstOrDefault(f=>!f.Optional&&string.IsNullOrWhiteSpace(values.GetValueOrDefault(f.Key)))?.Key;
    grid.SelectedItem=item;grid.ScrollIntoView(item);
    grid.CurrentCell=new DataGridCellInfo(item,grid.Columns.OfType<FieldColumn>().FirstOrDefault(c=>c.Field.Key==fieldKey)??grid.Columns[0]);
    grid.Focus();grid.BeginEdit();
   }
   feedback.Text="Neue Zeile · Pflichtfelder vervollständigen. Sie wird erst nach Bestätigung gespeichert.";
  }
  void StartDraft(bool copy){
   if(!MayCreate(name)||pending)return;
   if(drafts.TryGetValue(draftKey,out var existing)){InsertDraft(existing,true);return;}
   var fromRow=Current();if(copy&&(fromRow is null||Convert.ToInt64(fromRow["id"])<=0))return;
   var values=copy?GridDraft.Values(sheet,fromRow!.Row):new Dictionary<string,string?>(defaults??new());
   if(copy&&name=="appointments"){values["day"]=null;values["start"]=null;}
   if(!copy)foreach(var f in sheet.Fields){
    if(values.ContainsKey(f.Key))continue;
    if(f.Kind==Kind.Date&&f.Key!="dob"&&!f.Optional)values[f.Key]=Iso(f.Key=="monday"?Monday(day):from??day);
    if(f.Kind==Kind.Choice)values[f.Key]=f.Extra.Split('|')[0];
    if(f.Key=="minutes")values[f.Key]="30";if(f.Key=="quantity")values[f.Key]="1";
   }
   InsertDraft(values,true);
  }
  if(drafts.TryGetValue(draftKey,out var draftSeed))InsertDraft(draftSeed,false);
  void Details(){if(MayUpdate(name)&&!pending&&Current() is DataRowView r&&Convert.ToInt64(r["id"])>0){if(Edit(sheet,r.Row,defaults))Refresh();}}
  async Task DeleteSelection(){
   if(pending||Current() is not DataRowView r)return;
   long id=Convert.ToInt64(r["id"]);long rev=Convert.ToInt64(r["rev"]);
   if(id==0){drafts.Remove(draftKey);if(draft is not null)shown.Rows.Remove(draft);draft=null;feedback.Text="Ungespeicherte Zeile verworfen.";return;}
   if(!MayDelete(name))return;
   if(MessageBox.Show("Markierten Testdatensatz löschen?","NEOS",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
   pending=true;busyEdits++;grid.IsEnabled=false;
   try{await Task.Run(()=>store.Delete(name,id,rev));Refresh();feedback.Text="Datensatz gelöscht.";}
   catch(Exception e){feedback.Text=e.Message;}
   finally{grid.IsEnabled=true;busyEdits--;pending=false;}
  }
  if(create)controls.Children.Add(Button("+ Zeile",()=>StartDraft(false),true));
  if(write)controls.Children.Add(Button(compact?"Details":"Details …",Details));
  if(create&&!compact&&name=="appointments")controls.Children.Add(Button("Termin kopieren",()=>StartDraft(true)));
  if(delete&&!compact){var del=Button("Löschen",()=>{});del.Click+=async(_,_)=>await DeleteSelection();controls.Children.Add(del);}
  if(!compact)controls.Children.Add(Text("Zelle anklicken  ·  Enter / Tab speichert  ·  Esc verwirft",12,Muted));
  var menu=new ContextMenu();
  void Option(string label,Action action){var i=new MenuItem{Header=label};i.Click+=(_,_)=>action();menu.Items.Add(i);}
  if(create)Option("Neue Zeile",()=>StartDraft(false));
  if(write)Option("Details öffnen",Details);
  if(name=="appointments"){if(create)Option("Termin kopieren",()=>StartDraft(true));if(write)Option("Termin verschieben …",Details);}
  if(roleData is null){var cmCopy=new MenuItem{Header="Markierte Zellen kopieren",Command=ApplicationCommands.Copy,CommandTarget=grid};menu.Items.Add(cmCopy);}
  var paste=new MenuItem{Header="Mehrzellenblock einfügen",InputGestureText="Strg+V"};paste.Click+=async(_,_)=>await PasteBlock();if(write)menu.Items.Add(paste);
  var revert=new MenuItem{Header="Letzten Einfügeblock zurücknehmen",InputGestureText="Strg+Z"};revert.Click+=async(_,_)=>await UndoBlock();if(write)menu.Items.Add(revert);
  grid.PreviewKeyDown+=async (_,e)=>{
   if((Keyboard.Modifiers&ModifierKeys.Control)==0||FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject)?.IsEditing==true)return;
   if(e.Key==Key.V){e.Handled=true;await PasteBlock();}
   if(e.Key==Key.Z){e.Handled=true;await UndoBlock();}
  };

  var cmDelete=new MenuItem{Header="Zeile löschen / Entwurf verwerfen"};cmDelete.Click+=async (_,_)=>await DeleteSelection();if(create||delete)menu.Items.Add(cmDelete);grid.ContextMenu=menu;
  grid.PreviewMouseLeftButtonDown+=(_,e)=>{
   if(pending||(Keyboard.Modifiers&(ModifierKeys.Control|ModifierKeys.Shift|ModifierKeys.Alt))!=0)return;
   var cell=FindAncestor<DataGridCell>(e.OriginalSource as DependencyObject);
   if(cell is null||cell.IsEditing||cell.IsReadOnly)return;
   Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{if(cell.IsKeyboardFocusWithin&&grid.IsLoaded&&!pending)grid.BeginEdit();}));
  };
  grid.PreparingCellForEdit+=(_,e)=>Dispatcher.BeginInvoke(DispatcherPriority.Input,new Action(()=>{
   if(ParentOrChild<TextBox>(e.EditingElement) is TextBox text){text.Focus();text.SelectAll();}
   else ParentOrChild<ComboBox>(e.EditingElement)?.Focus();
  }));
  grid.CellEditEnding+=(_,e)=>{
   if(pending||e.EditAction!=DataGridEditAction.Commit||e.Column is not FieldColumn c||e.Row.Item is not DataRowView r)return;
   var f=c.Field;
   string? val=c.Combo?Convert.ToString(ParentOrChild<ComboBox>(e.EditingElement)?.SelectedValue,CultureInfo.InvariantCulture):ParentOrChild<TextBox>(e.EditingElement)?.Text;
   if(c.Combo&&ParentOrChild<ComboBox>(e.EditingElement) is null||!c.Combo&&ParentOrChild<TextBox>(e.EditingElement) is null)return;
   if(f.Kind==Kind.Link&&val=="0")val=null;
   bool isNew=Convert.ToInt64(r["id"])==0;
   GridChange? change=GridDraft.Capture(sheet,r.Row,f.Key,val);
   pending=true;busyEdits++;
   Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(async ()=>{
    try{
     if(isNew){
      var v=GridDraft.Values(sheet,r.Row);v[f.Key]=val;
      InsertDraft(v,false);
     }
     if(change is null){if(isNew)feedback.Text="Entwurf · Pflichtfelder noch nicht vollständig.";return;}
     grid.IsEnabled=false;
     feedback.Text="Änderung wird gespeichert …";
     await Task.Run(()=>store.Save(name,change.Id,change.Revision,change.Values));
     if(isNew){drafts.Remove(draftKey);draft=null;}
     Refresh();feedback.Text="Änderung bestätigt.";
    }catch(Exception error){
     feedback.Text=error is Conflict?"Konflikt: Eine andere Änderung ist neuer. F5 lädt den aktuellen Stand.":"Nicht gespeichert · "+error.Message;
    }finally{grid.IsEnabled=true;pending=false;busyEdits--;}
   }));
  };
  grid.BeginningEdit+=(_,e)=>{
   if(pending||e.Row.Item is not DataRowView row||
     (Convert.ToInt64(row["id"])==0?!MayCreate(name):!MayUpdate(name)))e.Cancel=true;
  };
  if(write&&name=="appointments")BeginMove(grid,()=>Current()?.Row);
  panel.Children.Add(controls);panel.Children.Add(grid);return panel;
 }
 sealed record AppointmentDrag(Guid Session,long Id,long Revision,Dictionary<string,string?> Values);
 void BeginMove(FrameworkElement source,Func<DataRow?> selected){
   Point? origin=null;AppointmentDrag? item=null;
   source.PreviewMouseLeftButtonDown+=(_,e)=>{
    origin=null;item=null;
    if((Keyboard.Modifiers&ModifierKeys.Alt)==0||busyEdits>0)return;
    var row=FindAncestor<DataGridRow>(e.OriginalSource as DependencyObject)?.Item as DataRowView;
    var data=row?.Row??selected();if(data is null||Convert.ToInt64(data["id"])<=0)return;
    origin=e.GetPosition(source);
    item=new(dragSession,Convert.ToInt64(data["id"]),Convert.ToInt64(data["rev"]),GridDraft.Values(Model.Get("appointments"),data));
   };
   source.PreviewMouseLeftButtonUp+=(_,_)=>{origin=null;item=null;};
   source.PreviewMouseMove+=(_,e)=>{
    if(e.LeftButton!=MouseButtonState.Pressed||origin is not Point p||item is not AppointmentDrag a)return;
    var v=e.GetPosition(source);
    if(Math.Abs(v.X-p.X)<SystemParameters.MinimumHorizontalDragDistance&&Math.Abs(v.Y-p.Y)<SystemParameters.MinimumVerticalDragDistance)return;
    origin=null;item=null;e.Handled=true;
    DragDrop.DoDragDrop(source,new DataObject(typeof(AppointmentDrag),a),DragDropEffects.Move);
   };
 }
 void AllowMove(FrameworkElement target,DateOnly date,long? area,string? label){
   target.AllowDrop=true;
   static AppointmentDrag? Data(DragEventArgs e)=>e.Data.GetDataPresent(typeof(AppointmentDrag))?e.Data.GetData(typeof(AppointmentDrag)) as AppointmentDrag:null;
   target.DragOver+=(_,e)=>{e.Effects=busyEdits==0&&Data(e) is AppointmentDrag a&&a.Session==dragSession?DragDropEffects.Move:DragDropEffects.None;e.Handled=true;};
   target.Drop+=async (_,e)=>{
    e.Handled=true;
    if(busyEdits>0||Data(e) is not AppointmentDrag a||a.Session!=dragSession)return;
    var change=new Dictionary<string,string?>(a.Values);
    var old=change["day"];var oldArea=change["area_id"];
    change["day"]=Iso(date);if(area.HasValue)change["area_id"]=area.Value.ToString(CultureInfo.InvariantCulture);
    if(old==change["day"]&&oldArea==change["area_id"])return;
    if(MessageBox.Show($"Termin von {old}, {change["start"]} auf {date:dd.MM.yyyy}, {change["start"]} verschieben?"+(label is null?"":"\nZielbereich: "+label),
        "NEOS · Termin verschieben",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
    busyEdits++;feedback.Text="Terminänderung wird geprüft …";
    try{await Task.Run(()=>store.Save("appointments",a.Id,a.Revision,change));Render();feedback.Text="Verschiebung bestätigt.";}
    catch(Exception x){feedback.Text="Termin nicht als verschoben bestätigt. "+x.Message;}
    finally{busyEdits--;}
   };
 }
 static T? FindAncestor<T>(DependencyObject? v) where T:DependencyObject{
  for(var o=v;o is not null;){
   if(o is T t)return t;
   o=o is Visual or System.Windows.Media.Media3D.Visual3D?VisualTreeHelper.GetParent(o):LogicalTreeHelper.GetParent(o);
  }return null;
 }
 static T? ParentOrChild<T>(DependencyObject? o) where T:DependencyObject{
  if(o is T t)return t;if(o is not Visual)return null;
  for(int j=0;j<VisualTreeHelper.GetChildrenCount(o);j++)if(ParentOrChild<T>(VisualTreeHelper.GetChild(o,j)) is T found)return found;
  return null;
 }
 sealed record Choice(long Key,string Label);
 sealed class FieldColumn(Field f,bool combo):DataGridTemplateColumn {
  public Field Field{get;}=f;
  public bool Combo{get;}=combo;
 }
 Choice[] Choices(Field f){
  if(f.Kind!=Kind.Link||roleData?.MayRead(f.Extra)==false)return [];
  if(labelCache.TryGetValue(f.Extra,out var cached))return cached;
  var p=f.Extra=="cases"&&roleData?.MayRead("patients")!=false?store.Read("patients").Rows.Cast<DataRow>().ToDictionary(r=>Convert.ToInt64(r["id"]),r=>r["name"].ToString()):null;
  var result=store.Read(f.Extra).Rows.Cast<DataRow>().Select(r=>new Choice(Convert.ToInt64(r["id"]),
    Store.Describe(f.Extra,r)+(p is not null&&p.TryGetValue(Convert.ToInt64(r["patient_id"]),out var n)?" · "+n:""))).ToArray();
  labelCache[f.Extra]=result;return result;
 }
 static DataTemplate CellTemplateFor(FrameworkElementFactory factory)=>new(){VisualTree=factory};
 DataGrid MakeGrid(DataTable dt,Sheet? sheet=null,bool compact=false,bool editable=false){
  var grid=new DataGrid{ItemsSource=dt.DefaultView,AutoGenerateColumns=sheet is null,IsReadOnly=!editable,SelectionMode=DataGridSelectionMode.Extended,SelectionUnit=DataGridSelectionUnit.CellOrRowHeader,ClipboardCopyMode=roleData is null?DataGridClipboardCopyMode.ExcludeHeader:DataGridClipboardCopyMode.None,AlternatingRowBackground=Color("#F2F7FC"),RowBackground=Paper,Background=Paper,BorderBrush=Line,BorderThickness=new(1),HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Line,RowHeight=compact?33:39,CanUserAddRows=false,EnableColumnVirtualization=true,EnableRowVirtualization=true};
  if(!SystemParameters.HighContrast)grid.ColumnHeaderStyle=StudioChrome.GridHeaders();
  if(sheet is not null)foreach(var f in sheet.Fields){
   if(compact&&(f.Key is "day" or "notes" or "minutes" or "type_id" or "appointment_id"))continue;
   if(!dt.Columns.Contains(f.Key))continue;
   var choices=Choices(f);
   var display=new Binding("["+f.Key+"]"){Mode=BindingMode.OneWay};if(f.Kind==Kind.Link)display.Converter=new LinkName(choices);
   var view=new FrameworkElementFactory(typeof(TextBlock));view.SetBinding(TextBlock.TextProperty,display);
   view.SetBinding(FrameworkElement.ToolTipProperty,display);
   view.SetValue(FrameworkElement.MarginProperty,Pad(8,4));view.SetValue(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center);
   if(f.Key=="status"&&!SystemParameters.HighContrast){
    var st=new Style(typeof(TextBlock));st.Setters.Add(new Setter(TextBlock.FontWeightProperty,FontWeights.SemiBold));
    foreach(var (label,bg,fg) in new[]{("Geplant","#E4F0FC","#124575"),("Bestätigt","#CEE9F7","#114D70"),("Laufend","#FBE8C7","#69420B"),("Abgeschlossen","#DDF1E6","#245239"),("Erledigt","#DDF1E6","#245239"),("Abgesagt","#FCE2E4","#822A34"),("Offen","#FBE8C7","#69420B"),("Aufgeklärt","#DDF1E6","#245239")}){
     var t=new DataTrigger{Binding=new Binding("["+f.Key+"]"),Value=label};
     t.Setters.Add(new Setter(TextBlock.BackgroundProperty,Color(bg)));t.Setters.Add(new Setter(TextBlock.ForegroundProperty,Color(fg)));st.Triggers.Add(t);
    }
    view.SetValue(FrameworkElement.StyleProperty,st);view.SetValue(TextBlock.PaddingProperty,Pad(6,3));
   }
   bool combo=f.Kind is Kind.Choice or Kind.Link;
   var col=new FieldColumn(f,combo){Header=f.Label,CellTemplate=CellTemplateFor(view),ClipboardContentBinding=display,SortMemberPath=f.Key,MinWidth=f.Key=="case_id"?190:73,
    Width=f.Kind is Kind.Time or Kind.Number?new DataGridLength(90):new DataGridLength(1,DataGridLengthUnitType.SizeToCells),IsReadOnly=!editable};
   if(editable){
    var edit=new FrameworkElementFactory(combo?typeof(ComboBox):typeof(TextBox));
    edit.SetValue(AutomationProperties.NameProperty,f.Label);
    var binding=new Binding("["+f.Key+"]"){Mode=BindingMode.TwoWay,UpdateSourceTrigger=UpdateSourceTrigger.Explicit};
    if(f.Kind==Kind.Choice){edit.SetValue(ItemsControl.ItemsSourceProperty,f.Extra.Split('|'));edit.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty,binding);}
    else if(f.Kind==Kind.Link){
     edit.SetValue(ItemsControl.ItemsSourceProperty,f.Optional?new[]{new Choice(0,"—")}.Concat(choices).ToArray():choices);
     edit.SetValue(ItemsControl.DisplayMemberPathProperty,"Label");edit.SetValue(System.Windows.Controls.Primitives.Selector.SelectedValuePathProperty,"Key");
     edit.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedValueProperty,binding);
    }else{edit.SetBinding(TextBox.TextProperty,binding);edit.SetValue(Control.PaddingProperty,Pad(4,3));}
    col.CellEditingTemplate=CellTemplateFor(edit);
   }
   grid.Columns.Add(col);
  }
  return grid;
 }
 sealed class LinkName(Choice[] values):IValueConverter {
  readonly Dictionary<long,string> map=values.ToDictionary(x=>x.Key,x=>x.Label);
  public object Convert(object value,Type type,object parameter,CultureInfo culture)=>value is long id?map.GetValueOrDefault(id)??"—":"—";
  public object ConvertBack(object value,Type type,object parameter,CultureInfo culture)=>Binding.DoNothing;
 }
 bool Edit(Sheet s,DataRow? existing,Dictionary<string,string?>? defaults,DateOnly? from=null,bool copy=false){
  var popup=new Window{Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=600,Height=690,MaxHeight=SystemParameters.WorkArea.Height*.94,Title=(existing==null||copy?"Neu · ":"Bearbeiten · ")+s.Label,Background=Milk,FontFamily=FontFamily,ResizeMode=ResizeMode.CanResize};
  var host=new DockPanel{Margin=new(20)};var buttons=new WrapPanel{Margin=new(0,12,0,0)};DockPanel.SetDock(buttons,Dock.Bottom);
  var warning=Text("",13,Color("#9C3426"),true);warning.Margin=new(0,0,0,10);DockPanel.SetDock(warning,Dock.Bottom);
  var fields=new Dictionary<string,Func<string?>>();var form=new StackPanel();
  foreach(var f in s.Fields){
   string? val=existing is null?defaults?.GetValueOrDefault(f.Key):Convert.ToString(existing[f.Key],CultureInfo.InvariantCulture);
   if(existing is null&&val is null){
    if(f.Kind==Kind.Date&&!f.Optional)val=Iso(f.Key=="dob"?new DateOnly(1980,1,1):f.Key=="monday"?Monday(day):from??day);
    if(f.Key=="minutes")val="30";if(f.Key=="quantity")val="1";
    if(f.Key=="start")val="08:00";if(f.Key=="end")val="16:00";
   }
   Control entry;
   if(f.Kind==Kind.Link) {
    var values=store.Read(f.Extra).Rows.Cast<DataRow>().Select(r=>new Choice((long)r["id"],Store.Describe(f.Extra,r))).ToList();
    if(f.Optional)values.Insert(0,new(0,"—"));
    var c=new ComboBox{ItemsSource=values,DisplayMemberPath="Label",SelectedValuePath="Key",IsTextSearchEnabled=true};
    if(long.TryParse(val,out var id))c.SelectedValue=id;else if(f.Optional)c.SelectedIndex=0;
    fields[f.Key]=()=>c.SelectedValue is long k&&k>0?k.ToString():null;entry=c;
   } else if(f.Kind==Kind.Choice){
    var c=new ComboBox{ItemsSource=f.Extra.Split('|'),SelectedIndex=0};if(!string.IsNullOrEmpty(val))c.SelectedItem=val;
    fields[f.Key]=()=>c.SelectedItem?.ToString();entry=c;
   } else if(f.Kind==Kind.Date){
    var p=new DatePicker();
    if(DateOnly.TryParseExact(val,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d))p.SelectedDate=d.ToDateTime(TimeOnly.MinValue);
    fields[f.Key]=()=>p.SelectedDate is DateTime date?Iso(DateOnly.FromDateTime(date)):p.Text;entry=p;
   }else{var box=new TextBox{Text=val??"",Padding=Pad(7,4)};fields[f.Key]=()=>box.Text;entry=box;}
   AutomationProperties.SetName(entry,f.Label);entry.Margin=new(0,2,0,12);entry.MinHeight=32;
   form.Children.Add(Text(f.Label+(f.Optional?"":" *"),13,Ink,true));form.Children.Add(entry);
  }
  var ok=Button("Änderung speichern",()=>{},true);ok.IsDefault=true;
  var cancel=Button("Abbrechen",()=>popup.DialogResult=false);cancel.IsCancel=true;bool saving=false;
  popup.Closing+=(_,e)=>{if(saving)e.Cancel=true;};
  ok.Click+=async (_,_)=>{
   if(saving)return;
   try{
    saving=true;ok.IsEnabled=false;cancel.IsEnabled=false;
    var values=fields.ToDictionary(k=>k.Key,k=>k.Value());
    long? id=existing is null||copy?null:(long)existing["id"];long rev=existing is null?0:(long)existing["rev"];
    await Task.Run(()=>store.Save(s.Table,id,rev,values));
    saving=false;popup.DialogResult=true;
   }catch(Exception e){warning.Text=e.Message;}
   finally{saving=false;ok.IsEnabled=true;cancel.IsEnabled=true;}
  };
  buttons.Children.Add(ok);buttons.Children.Add(cancel);
  host.Children.Add(buttons);host.Children.Add(warning);host.Children.Add(new ScrollViewer{Content=form,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});popup.Content=host;return popup.ShowDialog()==true;
 }
 UIElement Analytics(){
  if(roleData is not null)return roleData.Session.Has(PeerSpecial.Aggregate)
   ?Box(MakeGrid(roleData.AggregateView()))
   :Box(Text("Für dieses Testkonto sind keine Jahresaggregate freigegeben.",13,Muted));
  var grid=new DockPanel();var filters=new WrapPanel{Margin=new(0,0,0,7)};DockPanel.SetDock(filters,Dock.Top);
  var from=new DatePicker{Width=118,Margin=new(0,0,7,0)};var to=new DatePicker{Width=118,Margin=new(0,0,7,0)};AutomationProperties.SetName(from,"Von");AutomationProperties.SetName(to,"Bis");
  filters.Children.Add(Text("Von   "));filters.Children.Add(from);filters.Children.Add(Text("Bis   "));filters.Children.Add(to);
  TextBox Input(string title){filters.Children.Add(Text(title+"  ",12));var t=new TextBox{Width=112,Margin=new(0,0,7,0),Padding=Pad(3,5)};AutomationProperties.SetName(t,title);filters.Children.Add(t);return t;}
  var word=Input("Suchwort");var inc=Input("+ Device");var exc=Input("− Device");
  var structured=new WrapPanel{Margin=new(0,0,0,8)};
  var studyPanel=new Expander{Header="Fachfilter · Alter, Interventionsart und Beteiligte",Content=structured,Margin=new(0,0,0,8)};
  DockPanel.SetDock(studyPanel,Dock.Top);
  TextBox Age(string label){var t=new TextBox{Width=58,Margin=new(0,2,10,2),Padding=Pad(4,3)};structured.Children.Add(Text(label+"  ",12));structured.Children.Add(t);AutomationProperties.SetName(t,label);return t;}
  var min=Age("Alter ab");var max=Age("Alter bis");
  ComboBox StudyCombo(string label,string table){
   var rows=store.Read(table).Rows.Cast<DataRow>().Select(r=>new Choice(Convert.ToInt64(r["id"]),r["name"].ToString()!));
   var c=new ComboBox{Width=145,ItemsSource=new[]{new Choice(0,"Alle")}.Concat(rows).ToArray(),SelectedValuePath="Key",DisplayMemberPath="Label",SelectedIndex=0,Margin=new(0,2,10,2)};
   structured.Children.Add(Text(label+"  ",12));structured.Children.Add(c);AutomationProperties.SetName(c,label);return c;
  }
  var studyType=StudyCombo("Art","types");var studyStaff=StudyCombo("Beteiligte","staff");var studyRole=StudyCombo("Rolle","roles");
  static int? AgeVal(string? s){if(string.IsNullOrWhiteSpace(s))return null;if(int.TryParse(s,out var value)&&value is >=0 and <=130)return value;throw new ArgumentException("Alter muss zwischen 0 und 130 liegen.");}
  static long? LinkVal(ComboBox c)=>c.SelectedValue is long id&&id>0?id:null;
  StudyFilter Criteria()=>new(AgeVal(min.Text),AgeVal(max.Text),LinkVal(studyType),LinkVal(studyStaff),LinkVal(studyRole));

  var count=Text("",15,Sea,true);count.Margin=new(0,4,0,8);DockPanel.SetDock(count,Dock.Top);
  var host=new ContentControl();DataTable? current=null;
  DateOnly? D(DatePicker f)=>f.SelectedDate.HasValue?DateOnly.FromDateTime(f.SelectedDate.Value):null;
  void Display(DataTable result){
   current=result;
   if(result.Columns.Contains("Zeitraum")){
    filters.Visibility=Visibility.Collapsed;studyPanel.Visibility=Visibility.Collapsed;
    count.Text=result.Rows.Count==0?"Keine freigegebenen Jahresaggregate (mindestens fünf Interventionen je Jahr).":"Jahresaggregate · Kleingruppen unterdrückt";
   }
   else{var units=result.Rows.Cast<DataRow>().Sum(r=>Convert.ToInt64(r["Devices"]));count.Text=$"{result.Rows.Count} Interventionen   ·   {units} verwendete oder implantierte Devices";}
   host.Content=MakeGrid(result);
  }
  int querySerial=0;
  async void Query(){
   int ticket=++querySerial;
   try{
    var a=D(from);var b=D(to);if(a>b)throw new ArgumentException("Startdatum liegt nach dem Enddatum.");
    var w=word.Text??"";var i=inc.Text??"";var x=exc.Text??"";
    var criteria=Criteria();count.Text="Auswertung wird geladen …";
    var result=await Task.Run(()=>(lan is not null?(IData)lan:store).Research(a,b,w,i,x,criteria));
    if(ticket==querySerial)Display(result);
   }catch(Exception e){if(ticket==querySerial)count.Text=e.Message;}
  }
  filters.Children.Add(Button("Auswerten",()=>Run(Query),true));
  var row=new WrapPanel{Margin=new(0,0,0,9)};DockPanel.SetDock(row,Dock.Top);
  var saved=new ComboBox{ItemsSource=store.Read("queries").DefaultView,DisplayMemberPath="name",MinWidth=160,Margin=new(0,0,6,0)};
  AutomationProperties.SetName(saved,"Gespeicherte Auswertung");row.Children.Add(saved);
  row.Children.Add(Button("Laden",()=>Run(()=>{if(saved.SelectedItem is DataRowView r){
   foreach(var (picker,key) in new[]{(from,"after_day"),(to,"before_day")})picker.SelectedDate=DateTime.TryParseExact(r[key].ToString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?d:null;
   word.Text=r["word"].ToString();inc.Text=r["include_device"].ToString();exc.Text=r["exclude_device"].ToString();
   min.Text=r["age_min"].ToString();max.Text=r["age_max"].ToString();
   foreach(var (box,key) in new[]{(studyType,"study_type"),(studyStaff,"study_staff"),(studyRole,"study_role")})box.SelectedValue=r[key] is long id?id:0L;
   Query();
  }})));
  if(cache is null||cache.MayWrite("queries"))row.Children.Add(Button("Filter speichern",()=>Run(()=>{var f=Criteria();var d=new Dictionary<string,string?>{{"after_day",D(from)?.ToString("yyyy-MM-dd")},{"before_day",D(to)?.ToString("yyyy-MM-dd")},{"word",word.Text},{"include_device",inc.Text},{"exclude_device",exc.Text},
  {"age_min",f.MinAge?.ToString()},{"age_max",f.MaxAge?.ToString()},{"study_type",f.Type?.ToString()},{"study_staff",f.Staff?.ToString()},{"study_role",f.Role?.ToString()}};
  if(Edit(Model.Get("queries"),null,d)){if(cache is not null)Render();else saved.ItemsSource=store.Read("queries").DefaultView;}
  })));
  var export=Button("Export · Jahresaggregate",()=>{});
  export.Click+=async (_,_)=>{
   var dialog=new SaveFileDialog{FileName="NEOS-Demo-Jahresaggregate",Filter="Excel-Arbeitsmappe|*.xlsx|PDF-Dokument|*.pdf|CSV-Datei|*.csv",AddExtension=true,OverwritePrompt=false};
   if(dialog.ShowDialog(this)!=true)return;
   try{export.IsEnabled=false;
    var format=dialog.FilterIndex switch{1=>ExportFormat.Excel,2=>ExportFormat.Pdf,_=>ExportFormat.Csv};
    var ext=format switch{ExportFormat.Excel=>".xlsx",ExportFormat.Pdf=>".pdf",_=>".csv"};
    if(!Path.GetExtension(dialog.FileName).Equals(ext,StringComparison.OrdinalIgnoreCase))throw new IOException("Dateiendung und Exportformat stimmen nicht überein.");
    await Task.Run(()=>{var aggregate=(lan is not null?(IData)lan:store).ExportAggregate();TabularExports.WriteNew(dialog.FileName,aggregate,format);});
    feedback.Text="Nur Jahresaggregate exportiert. Keine Einzelzeilen.";
   }catch(Exception e){feedback.Text=e.Message;}finally{export.IsEnabled=true;}
  };
  row.Children.Add(export);
  grid.Children.Add(filters);grid.Children.Add(studyPanel);grid.Children.Add(row);grid.Children.Add(count);grid.Children.Add(host);
  if(lan is not null)Display(store.Research(null,null,"","",""));else Query();return grid;
 }
 UIElement Settings() {
  var tabs=new TabControl{Background=Milk,BorderThickness=new(0)};
  var common=new StackPanel();common.Children.Add(Text("Lokale Testumgebung",21,Ink,true));common.Children.Add(Text("Die Daten liegen ausschließlich im Programmordner. Dieser Stand ist nicht für echte Patientendaten oder Klinikbetrieb freigegeben.",14,Muted));
  if(lan is null&&roleData is null)common.Children.Add(Button("Geprüfte Testdaten-Sicherung anlegen",()=>Run(()=>{var d=new SaveFileDialog{FileName=$"NEOS-Demo-{DateTime.Now:yyyyMMdd-HHmmss}.sqlite",Filter="SQLite-Sicherung|*.sqlite",AddExtension=true};if(d.ShowDialog(this)==true){store.Backup(d.FileName);feedback.Text="Sicherung angelegt und auf Integrität geprüft.";}}),true));
  common.Children.Add(Text("Impressum",19,Sea,true));common.Children.Add(Text("Dr. med. Jens Maybaum · LOA Klinik für Neuroradiologie\nDr. med. Markus Lurz · LOA Klinik für Radiologie und Nuklearmedizin",14,Ink));
  tabs.Items.Add(new TabItem{Header="Betrieb & Impressum",Content=Box(common)});
  tabs.Items.Add(new TabItem{Header="Stammdaten",Content=Tabs(["areas","wards","staff","types","roles","makers","device_categories","devices"])});
  tabs.Items.Add(new TabItem{Header="Wochenvorlagen",Content=Tabs(["templates"])});
  var audit=new TabItem{Header="Änderungsverlauf"};
  tabs.Items.Add(audit);tabs.SelectionChanged+=async (_,e)=>{if(e.Source==tabs&&tabs.SelectedItem==audit)try{
   var data=await Task.Run(store.Audit);audit.Content=MakeGrid(data);
  }catch(Exception x){audit.Content=Text(x.Message,13);}};
  return tabs;
 }
}
