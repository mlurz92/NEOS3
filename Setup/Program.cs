using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using Neos;

internal static class Setup {
 [STAThread] static int Main(string[] args){
  try{
   bool smoke=args.Length==2&&args[0]=="--smoke-test"&&Path.GetFileName(args[1])=="neos-setup-smoke.txt"&&Directory.Exists(Path.GetDirectoryName(Path.GetFullPath(args[1])));
   if(args.Length>0&&!smoke)return 4;
   if(!smoke&&MessageBox.Show("NEOS3-Testversion für dieses Windows-Benutzerkonto installieren/aktualisieren?\nVorhandene Testdaten bleiben unverändert.","NEOS3 · Testinstallation",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes)return 0;
   var a=Assembly.GetExecutingAssembly();var v=a.GetName().Version!.ToString(3);
   using var source=a.GetManifestResourceStream("Neos.Payload")??throw new InvalidDataException("Kein Programmpaket enthalten.");
   using var key=a.GetManifestResourceStream("Neos.PayloadSha")??throw new InvalidDataException("Keine Prüfsumme enthalten.");
   using var reader=new StreamReader(key);string digest=reader.ReadToEnd().Trim();
   string root=smoke?Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!,"install"):UserInstall.WindowsInstallRoot();
   string run=UserInstall.Apply(root,v,source,digest);
   if(smoke){File.WriteAllText(args[1],run);return 0;}
   bool shortcut=true;
   try{
    var t=Type.GetTypeFromProgID("WScript.Shell")??throw new NotSupportedException();
    dynamic shell=Activator.CreateInstance(t)!;
    string folder=Environment.GetFolderPath(Environment.SpecialFolder.Programs);
    string link=Path.Combine(folder,"NEOS3 Testversion.lnk");dynamic item=shell.CreateShortcut(link);item.TargetPath=run;item.WorkingDirectory=Path.GetDirectoryName(run);item.Description="NEOS3 – nur fiktive Testdaten";item.IconLocation=run+",0";item.Save();
   }catch{shortcut=false;}
   string detail=shortcut?"Die Verknüpfung liegt im Startmenü.":"Startmenü-Verknüpfung nicht verfügbar:\n"+run;
   if(MessageBox.Show("Installation bestätigt. "+detail+"\n\nJetzt starten?","NEOS3",MessageBoxButton.YesNo,MessageBoxImage.Information)==MessageBoxResult.Yes)
    Process.Start(new ProcessStartInfo(run){WorkingDirectory=Path.GetDirectoryName(run)!,UseShellExecute=true});
   return 0;
  }catch(Exception e){
   if(args.Length==0)MessageBox.Show(e.Message,"NEOS3 · Installation nicht abgeschlossen",MessageBoxButton.OK,MessageBoxImage.Warning);
   return 1;
  }
 }
}
