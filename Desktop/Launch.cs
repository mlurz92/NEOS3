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
using System.Windows.Data;
using Microsoft.Win32;
using Neos;

namespace Neos.Desktop;
internal static class Launch {
 [STAThread] static void Main(){
  var app=new Application();
  try{
   var folder=Path.Combine(AppContext.BaseDirectory,"Testdaten");
   var config=Path.Combine(AppContext.BaseDirectory,"clinic-demo.json");
   if(File.Exists(config)){
    using var remote=LanStore.Windows(JsonSerializer.Deserialize<LanConfig>(File.ReadAllText(config),new JsonSerializerOptions{PropertyNameCaseInsensitive=true})??throw new IOException("Klinik-Testkonfiguration ungültig."));
    app.Run(new MainWindow(remote));
   }else{
    var store=new Store(Path.Combine(folder,"neos-demo.sqlite"),"DEMO:"+Environment.UserName);
    store.Initialize();store.Seed();app.Run(new MainWindow(store));
   }
  }catch(Exception e){MessageBox.Show("NEOS konnte nicht starten. Entpacken Sie das ZIP in einen beschreibbaren Ordner.\n\n"+e.Message,"NEOS · Startfehler",MessageBoxButton.OK,MessageBoxImage.Error);}
 }
}
internal sealed class MainWindow:Window {
 readonly IData store; readonly LanStore? lan; readonly RemoteView? cache; int loadSerial; bool loadingRemote; bool lastLoadOkay; readonly Grid work=new(); readonly StackPanel menu=new(); readonly TextBlock feedback=new();
 readonly List<Button> nav=new(); DateOnly day=DateOnly.FromDateTime(DateTime.Today); string section="Übersicht";
 string period="Tag", q="", group="", state=""; bool reloading;
 static readonly string[] Modules=["Übersicht","Tagesplanung","Monatsplanung","Interventionen","Patienten","Aufklärungen","Wochenplan","Dienstplanung","Aufgaben","Auswertungen","Einstellungen"];
 static readonly string[] Symbols=["▦","▤","▥","✚","◉","✓","▧","◷","☷","▥","⚙"];
 static readonly Brush Ink=Color("#12314E"), Muted=Color("#42627B"), Deep=Color("#09253E"), Sea=Color("#115988"), Milk=Color("#EFF6FC"), Line=Color("#D4E5F4"), Paper=Brushes.White;
 static Brush Color(string s)=>(Brush)new BrushConverter().ConvertFromString(s)!;
 static Thickness Pad(double x,double y)=>new(x,y,x,y);
 static TextBlock Text(string text,double size=14,Brush? color=null,bool bold=false)=>new(){Text=text,FontSize=size,Foreground=color??Ink,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center,TextWrapping=TextWrapping.Wrap};
 static Button Button(string text,Action action,bool primary=false){
  var b=new Button{Content=text,Padding=Pad(12,7),Margin=new Thickness(0,0,6,0),Foreground=primary?Paper:Ink,Background=primary?Sea:Paper,BorderBrush=Line,MinHeight=31,Cursor=Cursors.Hand};
  b.Click+=(_,_)=>action();return b;
 }
 static Border Box(UIElement child,Thickness? padding=null)=>new(){Child=child,Background=Paper,BorderBrush=Line,BorderThickness=new(1),CornerRadius=new(13),Padding=padding??new Thickness(14),Margin=new(0,0,0,10)};
 static void At(Grid g,UIElement e,int row=0,int col=0){Grid.SetRow(e,row);Grid.SetColumn(e,col);g.Children.Add(e);}
 static RowDefinition Auto()=>new(){Height=GridLength.Auto};
 static DateOnly Monday(DateOnly d)=>d.AddDays(-((int)d.DayOfWeek+6)%7);
 static string Iso(DateOnly d)=>d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
 public MainWindow(IData data){
  lan=data as LanStore;if(lan is not null)cache=new(lan);store=cache is not null?cache:data;Title="NEOS · Neuroradiologisches Organisations- und Ressourcen-System · TEST";Width=1390;Height=865;MinWidth=860;MinHeight=560;FontFamily=new FontFamily("Segoe UI");FontSize=14;Background=Milk;Foreground=Ink;WindowStartupLocation=WindowStartupLocation.CenterScreen;
  var root=new Grid();root.RowDefinitions.Add(new(){Height=new GridLength(89)});root.RowDefinitions.Add(new());root.ColumnDefinitions.Add(new(){Width=new GridLength(186)});root.ColumnDefinitions.Add(new());
  var header=new Grid{Background=new LinearGradientBrush(System.Windows.Media.Color.FromRgb(241,249,255),System.Windows.Media.Color.FromRgb(12,70,113),0)};
  header.ColumnDefinitions.Add(new(){Width=new GridLength(192)});header.ColumnDefinitions.Add(new());header.ColumnDefinitions.Add(new(){Width=new GridLength(220)});
  if(Artwork("logo.png",144,68) is Image logo)At(header,logo);else At(header,new Border{Child=Text("NEOS",40,Deep,true),Padding=new(20,0,0,0)});
  var title=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
  title.Children.Add(Text("Neuroradiologisches Organisations- und Ressourcen-System",17,Deep,true));
  title.Children.Add(Text("Klinik für Neuroradiologie  |  Klinikum St. Georg Leipzig",13,Deep));At(header,title,0,1);
  if(Artwork("header.png",150,86) is Image brain){brain.Opacity=.35;brain.HorizontalAlignment=HorizontalAlignment.Right;brain.Margin=new(0,0,35,0);At(header,brain,0,1);}
  var who=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new(8,0,8,0)};
  who.Children.Add(Text(DateTime.Today.ToString("ddd, dd.MM.yyyy",CultureInfo.GetCultureInfo("de-DE")),13,Paper,true));who.Children.Add(Text(lan is not null?"KLINIKNETZ-TEST · FIKTIVE DATEN":"EINZELPLATZ · FIKTIVE DATEN",11,Paper,true));At(header,who,0,2);
  At(root,header);Grid.SetColumnSpan(header,2);
  var rail=new DockPanel{Background=Deep,LastChildFill=true};
  if(Artwork("sidebar.png",136,136) is Image side){side.Opacity=.55;side.Margin=new(12);DockPanel.SetDock(side,Dock.Bottom);rail.Children.Add(side);}
  menu.Margin=new(9,12,9,10);rail.Children.Add(new ScrollViewer{Content=menu,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});At(root,rail,1,0);
  for(int i=0;i<Modules.Length;i++){
   string m=Modules[i];var b=Button("   "+Symbols[i]+"     "+m,()=>{section=m;q=group=state="";period="Tag";Render();});
   AutomationProperties.SetName(b,m);b.HorizontalContentAlignment=HorizontalAlignment.Left;b.Foreground=Paper;b.Background=Deep;b.BorderThickness=new(0);b.Padding=Pad(2,8);b.Margin=new(0,0,0,4);nav.Add(b);menu.Children.Add(b);
  }
  work.Margin=new Thickness(22,16,22,12);work.RowDefinitions.Add(Auto());work.RowDefinitions.Add(Auto());work.RowDefinitions.Add(new());work.RowDefinitions.Add(Auto());At(root,work,1,1);Content=root;
  KeyDown+=(_,e)=>{if(e.Key==Key.F5){Render();e.Handled=true;}};Render();
  if(lan is LanStore remote){
   var polling=new DispatcherTimer{Interval=TimeSpan.FromSeconds(8)};bool checking=false;long? seen=null;
   polling.Tick+=async (_,_)=>{
    if(checking || !IsActive || Keyboard.FocusedElement is TextBox or ComboBox or DatePicker)return;
    checking=true;
    try{long version=await Task.Run(remote.Version);if(!lastLoadOkay||!seen.HasValue||version!=seen.Value){seen=version;Render();}}
    catch(Exception){feedback.Text="Testserver nicht erreichbar · keine automatische Aktualisierung.";}
    finally{checking=false;}
   };
   polling.Start();Closed+=(_,_)=>polling.Stop();
  }
 }
 static Image? Artwork(string file,double w,double h) {
  string path=Path.Combine(AppContext.BaseDirectory,"Brand",file);
  if(!File.Exists(path))return null;
  try{return new Image{Source=new BitmapImage(new Uri(path)),Width=w,Height=h,Stretch=Stretch.Uniform,IsHitTestVisible=false};}catch{return null;}
 }
 void Render(){
  if(lan is null){Paint();return;}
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
     lastLoadOkay=false;work.Children.Clear();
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
   if(related)foreach(var e in Model.Get(table).Fields.Where(f=>f.Kind==Kind.Link))keys.Add(new(e.Extra));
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
  return (keys.ToArray(),section=="Übersicht"?day:null,section=="Auswertungen");
 }
 void Paint(){
  if(reloading)return;reloading=true;
  try{
   foreach(var (b,i) in nav.Select((b,i)=>(b,i))){bool active=Modules[i]==section;b.Background=active?Sea:Deep;b.FontWeight=active?FontWeights.SemiBold:FontWeights.Normal;}
   work.Children.Clear();var top=new StackPanel{Margin=new(0,0,0,11)};
   top.Children.Add(Text("NEOS    /    KLINIKORGANISATION",11,Sea,true));top.Children.Add(Text(section,33,Ink,true));At(work,top);
   bool dated=section is "Übersicht" or "Tagesplanung" or "Monatsplanung" or "Wochenplan" or "Dienstplanung" or "Aufklärungen";
   var tb=new WrapPanel{Margin=new(0,0,0,5)};
   if(dated){
    int step=section=="Wochenplan"?7:1;
    void Advance(int dir){day=section=="Monatsplanung"?day.AddMonths(dir):day.AddDays(step*dir);Render();}
    tb.Children.Add(Button("‹",()=>Advance(-1)));tb.Children.Add(Button("Heute",()=>{day=DateOnly.FromDateTime(DateTime.Today);Render();}));tb.Children.Add(Button("›",()=>Advance(1)));
    var dp=new DatePicker{SelectedDate=day.ToDateTime(TimeOnly.MinValue),Width=130,Margin=new(0,0,12,0)};
    dp.SelectedDateChanged+=(_,_)=>{if(dp.SelectedDate is DateTime d){day=DateOnly.FromDateTime(d);Render();}};AutomationProperties.SetName(dp,"Planungsdatum");tb.Children.Add(dp);
   }
   if(section=="Tagesplanung")foreach(var p in new[]{"Tag","Woche","Monat"})tb.Children.Add(Button(p,()=>{period=p;Render();},period==p));
   if(section is "Übersicht" or "Tagesplanung" or "Monatsplanung"){
    var box=new TextBox{Width=154,Text=q,VerticalContentAlignment=VerticalAlignment.Center,Margin=new(0,0,4,0)};
    AutomationProperties.SetName(box,"Patient oder Fallnummer");tb.Children.Add(box);
    var g=new ComboBox{Width=128,Margin=new(0,0,4,0),ItemsSource=new[]{""}.Concat(store.Read("areas").Rows.Cast<DataRow>().Select(x=>x["name"].ToString()!)).ToArray(),SelectedValue=group};
    AutomationProperties.SetName(g,"Arbeitsbereich");tb.Children.Add(g);
    var st=new ComboBox{Width=108,Margin=new(0,0,4,0),ItemsSource=new[]{"","Geplant","Bestätigt","Laufend","Abgeschlossen","Abgesagt"},SelectedValue=state};
    AutomationProperties.SetName(st,"Status");tb.Children.Add(st);
    void Apply(){q=box.Text;group=g.SelectedValue?.ToString()??"";state=st.SelectedValue?.ToString()??"";Render();}
    box.KeyDown+=(_,e)=>{if(e.Key==Key.Enter)Apply();};tb.Children.Add(Button("Filtern",Apply));tb.Children.Add(Button("Zurücksetzen",()=>{q=group=state="";Render();}));
   }
   if(tb.Children.Count>0)At(work,Box(tb,Pad(9,6)),1);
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
   feedback.Margin=new(0,8,0,0);feedback.Foreground=Muted;feedback.FontSize=12;
   feedback.Text=lan is not null?"Kliniknetz-Test  ·  Fiktive Daten  ·  F5 aktualisiert":"Lokaler Testbetrieb   ·   F5 aktualisiert   ·   Keine Verbindung zu Servern";
   At(work,feedback,3);
  }catch(Exception e){At(work,Text(e.Message,15,Ink),2);}
  finally{reloading=false;}
 }
 void Run(Action a){
  try{a();}catch(Exception e){MessageBox.Show(e is Conflict?e.Message:"Änderung nicht durchgeführt.\n"+e.Message,"NEOS",MessageBoxButton.OK,MessageBoxImage.Warning);}
 }
 (DateOnly,DateOnly) Range()=>period switch{"Woche"=>(Monday(day),Monday(day).AddDays(6)),"Monat"=>(new(day.Year,day.Month,1),new(day.Year,day.Month,DateTime.DaysInMonth(day.Year,day.Month))),_=>(day,day)};
 UIElement Planning(){var (l,r)=Range();return Records("appointments",l,r,FilterAppointments(l,r));}
 DataTable FilterAppointments(DateOnly start,DateOnly end) {
  var t=store.Read("appointments",start,end);var areas=store.Read("areas").Rows.Cast<DataRow>().ToDictionary(x=>(long)x["id"],x=>x["name"].ToString());
  var cr=store.Read("cases").Rows.Cast<DataRow>().ToDictionary(x=>(long)x["id"]);var pt=store.Read("patients").Rows.Cast<DataRow>().ToDictionary(x=>(long)x["id"]);
  var result=t.Clone();
  foreach(DataRow r in t.Rows){
   var c=cr[(long)r["case_id"]];var p=pt[(long)c["patient_id"]];
   if((group==""||group==areas[(long)r["area_id"]])&&(state==""||Equals(state,r["status"]))&&(q.Trim()==""||(c["number"]+" "+p["name"]+" "+p["code"]).Contains(q.Trim(),StringComparison.CurrentCultureIgnoreCase)))result.ImportRow(r);
  }return result;
 }
 UIElement Overview(){
  var stack=new StackPanel();
  var data=FilterAppointments(day,day);
  var warning=store.Overlaps(day).Rows.Count;stack.Children.Add(Box(Text(warning==0?"Keine zeitlichen Überschneidungen erkannt.":$"{warning} zeitliche Überschneidung(en) bei Personal oder Arbeitsbereich.",13,warning==0?Muted:Color("#9C3426"))));
  var panels=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
  foreach(DataRow a in store.Read("areas").Rows){
   if(group!=""&&!Equals(group,a["name"]))continue;
   var table=data.Clone();foreach(DataRow r in data.Rows)if(Equals(r["area_id"],a["id"]))table.ImportRow(r);
   var p=new DockPanel();var h=Text(a["name"].ToString()!,17,Sea,true);h.Margin=new(0,0,0,8);DockPanel.SetDock(h,Dock.Top);p.Children.Add(h);
   p.Children.Add(Records("appointments",day,day,table,compact:true,defaults:new(){{"area_id",a["id"].ToString()}}));
   var b=Box(p,Pad(9,8));b.Margin=new(0,0,10,10);b.Height=215;panels.Children.Add(b);
  }
  stack.Children.Add(panels);var consent=Records("consents",day,day,compact:true);var c=new DockPanel();var lab=Text("Aufklärungen",17,Sea,true);DockPanel.SetDock(lab,Dock.Top);c.Children.Add(lab);c.Children.Add(consent);var cb=Box(c);cb.Height=225;stack.Children.Add(cb);
  return new ScrollViewer{Content=stack,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
 }
 UIElement Month(){
  var start=new DateOnly(day.Year,day.Month,1);var last=start.AddMonths(1).AddDays(-1);
  var data=FilterAppointments(start,last).Rows.Cast<DataRow>().ToLookup(r=>Convert.ToString(r["day"]));
  var g=new Grid();for(int i=0;i<7;i++)g.ColumnDefinitions.Add(new());
  g.RowDefinitions.Add(Auto());for(int i=0;i<6;i++)g.RowDefinitions.Add(new());
  string[] names=["Montag","Dienstag","Mittwoch","Donnerstag","Freitag","Samstag","Sonntag"];
  for(int i=0;i<7;i++)At(g,new Border{Child=Text(names[i],12,Sea,true),Padding=new(7)},0,i);
  for(int i=0;i<42;i++){
   var x=Monday(start).AddDays(i);var items=data[Iso(x)].ToArray();var p=new StackPanel();
   p.Children.Add(Text(x.ToString("dd.MM."),14,x.Month==day.Month?Ink:Muted,true));
   foreach(var r in items.Take(3))p.Children.Add(Text(r["start"]+" · "+r["status"],11,Sea));
   if(items.Length>3)p.Children.Add(Text($"+ {items.Length-3} weitere",11,Muted));
   var b=new Button{Content=p,HorizontalContentAlignment=HorizontalAlignment.Stretch,VerticalContentAlignment=VerticalAlignment.Top,Padding=new(6),Margin=new(2),BorderBrush=Line,Background=x==day?Color("#D9EAFA"):x.Month==day.Month?Paper:Milk};
   AutomationProperties.SetName(b,$"{x:dd.MM.yyyy}, {items.Length} Termine");b.Click+=(_,_)=>{day=x;section="Tagesplanung";period="Tag";Render();};At(g,b,1+i/7,i%7);
  }
  return new ScrollViewer{Content=g,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,VerticalContentAlignment=VerticalAlignment.Stretch};
 }
 UIElement Week(){
  var mon=Monday(day);var current=Records("week_rows",mon,mon,defaults:new(){{"monday",Iso(mon)},{"position",(store.Read("week_rows",mon,mon).Rows.Cast<DataRow>().Select(r=>Convert.ToInt64(r["position"])).DefaultIfEmpty(0).Max()+1).ToString()}});
  var host=new DockPanel();var bar=new WrapPanel{Margin=new(0,0,0,8)};DockPanel.SetDock(bar,Dock.Top);
  bar.Children.Add(Text($"KW {ISOWeek.GetWeekOfYear(mon.ToDateTime(TimeOnly.MinValue)):00}/{ISOWeek.GetYear(mon.ToDateTime(TimeOnly.MinValue))}    ",15,Sea,true));
  var t=new ComboBox{ItemsSource=store.Read("templates").Rows.Cast<DataRow>().Select(r=>r["name"].ToString()).Distinct().ToArray(),MinWidth=160,Margin=new(5,0,8,0),SelectedIndex=0};AutomationProperties.SetName(t,"Wochenplanvorlage");bar.Children.Add(t);
  if(cache is null||cache.MayWrite("week_rows")){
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
  tabs.SelectedIndex=0;Fill();return tabs;
 }
 UIElement Records(string name,DateOnly? from=null,DateOnly? to=null,DataTable? table=null,bool compact=false,Dictionary<string,string?>? defaults=null,Action? refresh=null){
  if(cache?.Denied(name,from,to)==true)return Box(Text("Diese Ansicht ist für das aktuelle Testkonto nicht freigegeben.",13,Muted));
  var s=Model.Get(name);table??=store.Read(name,from,to);var g=MakeGrid(table,s,compact);var panel=new DockPanel();
  if(cache is not null&&!cache.MayWrite(name)){panel.Children.Add(g);return panel;}
  var controls=new WrapPanel{Margin=new(0,0,0,9)};DockPanel.SetDock(controls,Dock.Top);
  void Refresh(){if(refresh is not null)refresh();else Render();}
  void EditSelected(){if(g.SelectedItem is DataRowView r){if(Edit(s,r.Row,defaults))Refresh();}else feedback.Text="Bitte zuerst einen Eintrag markieren.";}
  controls.Children.Add(Button("+ Neu",()=>{if(Edit(s,null,defaults,from))Refresh();},true));
  controls.Children.Add(Button("Bearbeiten",EditSelected));
  if(!compact){
   var delete=Button("Löschen",()=>{});
   delete.Click+=async (_,_)=>{
    if(g.SelectedItem is not DataRowView r)return;
    if(MessageBox.Show("Markierten Testdatensatz löschen?","NEOS",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return;
    long id=(long)r["id"], rev=(long)r["rev"];
    delete.IsEnabled=false;
    try{await Task.Run(()=>store.Delete(name,id,rev));Refresh();}catch(Exception e){feedback.Text=e.Message;}
    finally{delete.IsEnabled=true;}
   };
   controls.Children.Add(delete);
   if(name=="appointments")controls.Children.Add(Button("Kopieren",()=>{if(g.SelectedItem is DataRowView r&&Edit(s,r.Row,defaults,from,copy:true))Refresh();}));
  }
  g.MouseDoubleClick+=(_,e)=>{if(e.OriginalSource is DependencyObject v&&System.Windows.Controls.ItemsControl.ContainerFromElement(g,v) is DataGridRow)EditSelected();};
  g.KeyDown+=(_,e)=>{if(e.Key==Key.F2){EditSelected();e.Handled=true;}};
  panel.Children.Add(controls);panel.Children.Add(g);return panel;
 }
 sealed record Choice(long Key,string Label);
 DataGrid MakeGrid(DataTable dt,Sheet? sheet=null,bool compact=false){
  var grid=new DataGrid{ItemsSource=dt.DefaultView,AutoGenerateColumns=sheet is null,IsReadOnly=true,SelectionMode=DataGridSelectionMode.Single,AlternatingRowBackground=Color("#F2F7FC"),RowBackground=Paper,Background=Paper,BorderBrush=Line,BorderThickness=new(1),HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Line,RowHeight=compact?27:33,CanUserAddRows=false,EnableColumnVirtualization=true,EnableRowVirtualization=true};
  if(sheet is not null)foreach(var f in sheet.Fields){
   if(compact&&(f.Key is "day" or "notes" or "minutes" or "type_id" or "appointment_id"))continue;
   if(f.Kind==Kind.Link){
    var values=store.Read(f.Extra).Rows.Cast<DataRow>().Select(r=>new Choice((long)r["id"],Store.Describe(f.Extra,r))).ToArray();
    grid.Columns.Add(new DataGridTextColumn{Header=f.Label,Binding=new Binding("["+f.Key+"]"){Converter=new LinkName(values)},Width=new DataGridLength(1,DataGridLengthUnitType.SizeToCells),MinWidth=76});
   }else grid.Columns.Add(new DataGridTextColumn{Header=f.Label,Binding=new Binding("["+f.Key+"]"),Width=f.Kind is Kind.Time or Kind.Number?new DataGridLength(85):new DataGridLength(1,DataGridLengthUnitType.SizeToCells),MinWidth=74});
  }
  return grid;
 }
 sealed class LinkName(Choice[] values):IValueConverter {
  public object Convert(object value,Type type,object parameter,CultureInfo culture)=>value is long id?values.FirstOrDefault(c=>c.Key==id)?.Label??"—":"—";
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
  var grid=new DockPanel();var filters=new WrapPanel{Margin=new(0,0,0,7)};DockPanel.SetDock(filters,Dock.Top);
  var from=new DatePicker{Width=118,Margin=new(0,0,7,0)};var to=new DatePicker{Width=118,Margin=new(0,0,7,0)};AutomationProperties.SetName(from,"Von");AutomationProperties.SetName(to,"Bis");
  filters.Children.Add(Text("Von   "));filters.Children.Add(from);filters.Children.Add(Text("Bis   "));filters.Children.Add(to);
  TextBox Input(string title){filters.Children.Add(Text(title+"  ",12));var t=new TextBox{Width=112,Margin=new(0,0,7,0),Padding=Pad(3,5)};AutomationProperties.SetName(t,title);filters.Children.Add(t);return t;}
  var word=Input("Suchwort");var inc=Input("+ Device");var exc=Input("− Device");
  var count=Text("",15,Sea,true);count.Margin=new(0,4,0,8);DockPanel.SetDock(count,Dock.Top);
  var host=new ContentControl();DataTable? current=null;
  DateOnly? D(DatePicker f)=>f.SelectedDate.HasValue?DateOnly.FromDateTime(f.SelectedDate.Value):null;
  void Display(DataTable result){
   current=result;
   if(result.Columns.Contains("Zeitraum"))count.Text=result.Rows.Count==0?"Keine freigegebenen Jahresaggregate (mindestens fünf Interventionen je Jahr).":"Jahresaggregate · Kleingruppen unterdrückt";
   else{var units=result.Rows.Cast<DataRow>().Sum(r=>Convert.ToInt64(r["Devices"]));count.Text=$"{result.Rows.Count} Interventionen   ·   {units} verwendete oder implantierte Devices";}
   host.Content=MakeGrid(result);
  }
  int querySerial=0;
  async void Query(){
   int ticket=++querySerial;
   try{
    var a=D(from);var b=D(to);if(a>b)throw new ArgumentException("Startdatum liegt nach dem Enddatum.");
    var w=word.Text??"";var i=inc.Text??"";var x=exc.Text??"";
    count.Text="Auswertung wird geladen …";
    var result=await Task.Run(()=>(lan is not null?(IData)lan:store).Research(a,b,w,i,x));
    if(ticket==querySerial)Display(result);
   }catch(Exception e){if(ticket==querySerial)count.Text=e.Message;}
  }
  filters.Children.Add(Button("Auswerten",()=>Run(Query),true));
  var row=new WrapPanel{Margin=new(0,0,0,9)};DockPanel.SetDock(row,Dock.Top);
  var saved=new ComboBox{ItemsSource=store.Read("queries").DefaultView,DisplayMemberPath="name",MinWidth=160,Margin=new(0,0,6,0)};
  AutomationProperties.SetName(saved,"Gespeicherte Auswertung");row.Children.Add(saved);
  row.Children.Add(Button("Laden",()=>Run(()=>{if(saved.SelectedItem is DataRowView r){
   foreach(var (picker,key) in new[]{(from,"after_day"),(to,"before_day")})picker.SelectedDate=DateTime.TryParseExact(r[key].ToString(),"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)?d:null;
   word.Text=r["word"].ToString();inc.Text=r["include_device"].ToString();exc.Text=r["exclude_device"].ToString();Query();
  }})));
  if(cache is null||cache.MayWrite("queries"))row.Children.Add(Button("Filter speichern",()=>{var d=new Dictionary<string,string?>{{"after_day",D(from)?.ToString("yyyy-MM-dd")},{"before_day",D(to)?.ToString("yyyy-MM-dd")},{"word",word.Text},{"include_device",inc.Text},{"exclude_device",exc.Text}};if(Edit(Model.Get("queries"),null,d))saved.ItemsSource=store.Read("queries").DefaultView;}));
  var export=Button("CSV · Jahresaggregate",()=>{});
  export.Click+=async (_,_)=>{
   var dialog=new SaveFileDialog{FileName="NEOS-Demo-Jahresaggregate.csv",Filter="CSV|*.csv",AddExtension=true};
   if(dialog.ShowDialog(this)!=true)return;
   try{export.IsEnabled=false;
    var aggregate=await Task.Run(()=>(lan is not null?(IData)lan:store).ExportAggregate());
    using var stream=new FileStream(dialog.FileName,FileMode.CreateNew,FileAccess.Write);using var writer=new StreamWriter(stream,new System.Text.UTF8Encoding(true));writer.Write(Store.Csv(aggregate));
    feedback.Text="Nur Jahresaggregate exportiert. Keine Einzelzeilen.";
   }catch(Exception e){feedback.Text=e.Message;}finally{export.IsEnabled=true;}
  };
  row.Children.Add(export);
  grid.Children.Add(filters);grid.Children.Add(row);grid.Children.Add(count);grid.Children.Add(host);
  if(lan is not null)Display(store.Research(null,null,"","",""));else Query();return grid;
 }
 UIElement Settings() {
  var tabs=new TabControl{Background=Milk,BorderThickness=new(0)};
  var common=new StackPanel();common.Children.Add(Text("Lokale Testumgebung",21,Ink,true));common.Children.Add(Text("Die Daten liegen ausschließlich im Programmordner. Dieser Stand ist nicht für echte Patientendaten oder Klinikbetrieb freigegeben.",14,Muted));
  common.Children.Add(Button("Geprüfte Testdaten-Sicherung anlegen",()=>Run(()=>{var d=new SaveFileDialog{FileName=$"NEOS-Demo-{DateTime.Now:yyyyMMdd-HHmmss}.sqlite",Filter="SQLite-Sicherung|*.sqlite",AddExtension=true};if(d.ShowDialog(this)==true){store.Backup(d.FileName);feedback.Text="Sicherung angelegt und auf Integrität geprüft.";}}),true));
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
