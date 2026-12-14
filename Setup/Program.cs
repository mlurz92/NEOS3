using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Windows;
using Neos;

internal static class Setup {
#if NEOS_PEER_PACKAGE
 const string ShortcutName="NEOS3 Peer-Test.lnk";
 const string Label="NEOS3 · Geschützter Peer-Test";
 static string InstallRoot()=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"NEOS3-Peer-Test","Client");
#else
 const string ShortcutName="NEOS3 Testversion.lnk";
 const string Label="NEOS3 · Testinstallation";
 static string InstallRoot()=>UserInstall.WindowsInstallRoot();
#endif
 [STAThread] static int Main(string[] args){
  try{
   if(args is ["--package-digest",var destination])return PackageDigest(destination);
   bool smoke=args.Length==2&&args[0]=="--smoke-test"&&Path.GetFileName(args[1])=="neos-setup-smoke.txt"&&Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(args[1])));
   if(args.Length>0&&!smoke)return 4;
   if(!smoke&&MessageBox.Show(Label+" für dieses Windows-Benutzerkonto installieren/aktualisieren?\nVorhandene Testdaten bleiben unverändert. Verknüpfungen werden auf dem Desktop und im Startmenü angelegt.",Label,MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return 0;
   var a=Assembly.GetExecutingAssembly();var v=a.GetName().Version!.ToString(3);
   using var source=a.GetManifestResourceStream("Neos.Payload")??throw new InvalidDataException("Kein Programmpaket enthalten.");
   using var key=a.GetManifestResourceStream("Neos.PayloadSha")??throw new InvalidDataException("Keine Prüfsumme enthalten.");
   using var reader=new StreamReader(key);string digest=reader.ReadToEnd().Trim();
   string? scratch=smoke?Path.GetDirectoryName(Path.GetFullPath(args[1])):null;
   string root=scratch is not null?Path.Combine(scratch,"install"):InstallRoot();
   string run=UserInstall.Apply(root,v,source,digest);
   if(scratch is not null){
    var desktop=Path.Combine(scratch,"smoke-desktop");var start=Path.Combine(scratch,"smoke-start");
    Directory.CreateDirectory(desktop);Directory.CreateDirectory(start);
    WriteShortcut(desktop,run,root);WriteShortcut(start,run,root);
    File.WriteAllText(args[1],run);return 0;
   }
   List<string> confirmed=[],failed=[];
   foreach(var (folder,name) in new[]{
    (Environment.SpecialFolder.DesktopDirectory,"Desktop"),
    (Environment.SpecialFolder.Programs,"Startmenü")
   }){
    try{WriteShortcut(Environment.GetFolderPath(folder),run,root);confirmed.Add(name);}
    catch(Exception e){failed.Add(name+": "+e.Message);}
   }
   string detail=confirmed.Count==0?"Keine Verknüpfung bestätigt.":"Verknüpfung bestätigt: "+string.Join(" und ",confirmed)+".";
   if(failed.Count>0)detail+="\nNicht erstellt: "+string.Join("\n",failed)+"\nProgramm: "+run;
   if(MessageBox.Show("Installation bestätigt. "+detail+"\n\nJetzt starten?","NEOS3",MessageBoxButton.YesNo,MessageBoxImage.Information)==MessageBoxResult.Yes)
    Process.Start(new ProcessStartInfo(run){WorkingDirectory=Path.GetDirectoryName(run)!,UseShellExecute=true});
   return 0;
  }catch(Exception e){
   if(args.Length==0)MessageBox.Show(e.Message,"NEOS3 · Installation nicht abgeschlossen",MessageBoxButton.OK,MessageBoxImage.Warning);
   else if(args is ["--smoke-test",var result])File.WriteAllText(result,"FAILED: "+e.Message);
   return 1;
  }
 }
 static int PackageDigest(string destination){
  string path=Path.GetFullPath(destination);
  if(Path.GetFileName(path)!="neos-payload-digest.txt"||!Directory.Exists(Path.GetDirectoryName(path)))return 4;
  var assembly=Assembly.GetExecutingAssembly();
  using var payload=assembly.GetManifestResourceStream("Neos.Payload")??throw new InvalidDataException("Kein Programmpaket enthalten.");
  using var expected=assembly.GetManifestResourceStream("Neos.PayloadSha")??throw new InvalidDataException("Paket-Hash fehlt.");
  using var reader=new StreamReader(expected);
  string digest=Convert.ToHexString(SHA256.HashData(payload));
  if(!string.Equals(digest,reader.ReadToEnd().Trim(),StringComparison.OrdinalIgnoreCase))
   throw new InvalidDataException("Das eingebettete Paket stimmt nicht mit seinem Hash überein.");
  using var target=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
  using var writer=new StreamWriter(target);
  writer.WriteLine(digest.ToLowerInvariant());
  return 0;
 }
 static void WriteShortcut(string folder,string exe,string installRoot){
  if(string.IsNullOrWhiteSpace(folder)||!Directory.Exists(folder))throw new IOException("Windows-Ordner ist nicht verfügbar.");
  var t=Type.GetTypeFromProgID("WScript.Shell")??throw new NotSupportedException("Windows-Verknüpfungsdienst ist nicht verfügbar.");
  dynamic shell=Activator.CreateInstance(t)!;
  var link=Path.Combine(folder,ShortcutName);
  bool ownsPrior=File.Exists(link);
  if(ownsPrior){
   if((File.GetAttributes(link)&FileAttributes.ReparsePoint)!=0)throw new IOException("Umgeleitete bestehende Verknüpfung nicht verändert.");
   var prior=(string)shell.CreateShortcut(link).TargetPath;
   if(string.IsNullOrWhiteSpace(prior)||!Path.GetFileName(prior).Equals("NEOS.exe",StringComparison.OrdinalIgnoreCase)||
      !UserInstall.IsInstalled(Path.GetDirectoryName(prior)??"",installRoot))
    throw new IOException("Vorhandener gleichnamiger Eintrag gehört nicht zu dieser Installation.");
  }
  var stage=Path.Combine(folder,".neos3-"+Guid.NewGuid().ToString("N")+".lnk");
  try{
   dynamic item=shell.CreateShortcut(stage);
   item.TargetPath=exe;item.WorkingDirectory=Path.GetDirectoryName(exe);item.Description="NEOS3 – nur fiktive Testdaten";item.IconLocation=exe+",0";
   item.Save();
   dynamic check=shell.CreateShortcut(stage);
   string target=Path.GetFullPath((string)check.TargetPath), icon=((string)check.IconLocation).Replace(", ",",");
   if(!string.Equals(target,exe,StringComparison.OrdinalIgnoreCase)||!string.Equals(icon,exe+",0",StringComparison.OrdinalIgnoreCase))
    throw new IOException("Ziel oder App-Icon konnten nicht verifiziert werden.");
   File.Move(stage,link,overwrite:ownsPrior);
  }finally{if(File.Exists(stage))File.Delete(stage);}
 }
}
