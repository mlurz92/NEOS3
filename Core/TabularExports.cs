using System.Data;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Neos;

public enum ExportFormat { Csv, Excel, Pdf }
/// <summary>Exports only the already authorized, schematized annual aggregate result.</summary>
public static class TabularExports{
 static readonly string[] Fields=["Zeitraum","Interventionen","Materialeinheiten"];
 public static void Validate(DataTable data) {
  if(!data.Columns.Cast<DataColumn>().Select(x=>x.ColumnName).SequenceEqual(Fields))
   throw new InvalidDataException("Der Export akzeptiert ausschließlich die Jahresaggregate des NEOS-Servers.");
  var years=new HashSet<int>();
  foreach(DataRow r in data.Rows) {
   if(!int.TryParse(Convert.ToString(r[0],CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out int year)
      || year is <1900 or >9999 || !years.Add(year)
      || !long.TryParse(Convert.ToString(r[1],CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out long n) || n<5
      || !long.TryParse(Convert.ToString(r[2],CultureInfo.InvariantCulture),NumberStyles.None,CultureInfo.InvariantCulture,out long total) || total<0)
     throw new InvalidDataException("Unzulässige oder zu kleine Aggregatgruppe. Keine Datei erzeugt.");
  }
 }
 public static void WriteNew(string path,DataTable data,ExportFormat format){
  Validate(data);path=Path.GetFullPath(path);
  if(File.Exists(path))throw new IOException("Vorhandene Dateien werden nicht überschrieben.");
  var tmp=Path.Combine(Path.GetDirectoryName(path)!, ".neos-export-"+Guid.NewGuid().ToString("N")+".part");
  try{
   using(var output=new FileStream(tmp,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
    Write(output,data,format);output.Flush(true);
   }
   File.Move(tmp,path,overwrite:false);
  }finally{File.Delete(tmp);}
 }
 public static void Write(Stream target,DataTable data,ExportFormat format){
  Validate(data);
  switch(format){
   case ExportFormat.Csv:
    using(var w=new StreamWriter(target,new UTF8Encoding(true),leaveOpen:true))w.Write(Store.Csv(data));break;
   case ExportFormat.Excel:Excel(target,data);break;
   case ExportFormat.Pdf:Pdf(target,data);break;
   default:throw new ArgumentOutOfRangeException(nameof(format));
  }
 }
 const string Main="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
 static void Excel(Stream output, DataTable data){
  using var zip=new ZipArchive(output,ZipArchiveMode.Create,leaveOpen:true);
  void Text(string path,string content){
   using var w=new StreamWriter(zip.CreateEntry(path).Open(),new UTF8Encoding(false));w.Write(content);
  }
  Text("[Content_Types].xml","""
  <?xml version="1.0" encoding="UTF-8"?>
  <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>
  """);
  Text("_rels/.rels","""
  <?xml version="1.0" encoding="UTF-8"?>
  <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml" /></Relationships>
  """);
  Text("xl/workbook.xml","""
  <?xml version="1.0" encoding="UTF-8"?>
  <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="NEOS-Demo Jahresaggregate" sheetId="1" r:id="rId1"/></sheets></workbook>
  """);
  Text("xl/_rels/workbook.xml.rels","""
  <?xml version="1.0" encoding="UTF-8"?>
  <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml" /></Relationships>
  """);
  using var entry=zip.CreateEntry("xl/worksheets/sheet1.xml").Open();
  using var xml=XmlWriter.Create(entry,new XmlWriterSettings{Encoding=new UTF8Encoding(false),CheckCharacters=true});
  xml.WriteStartDocument();xml.WriteStartElement("worksheet",Main);
  xml.WriteStartElement("cols",Main);
  for(int i=1;i<=3;i++){xml.WriteStartElement("col",Main);xml.WriteAttributeString("min",i.ToString());xml.WriteAttributeString("max",i.ToString());xml.WriteAttributeString("width",i==3?"24":"21");xml.WriteAttributeString("customWidth","1");xml.WriteEndElement();}
  xml.WriteEndElement();xml.WriteStartElement("sheetData",Main);
  void Row(int index,IEnumerable<string> values,bool numbers){
   xml.WriteStartElement("row",Main);xml.WriteAttributeString("r",index.ToString(CultureInfo.InvariantCulture));
   int k=0;
   foreach(var v in values){
    xml.WriteStartElement("c",Main);xml.WriteAttributeString("r",((char)('A'+k++)).ToString()+index);
    if(numbers)xml.WriteElementString("v",Main,v);
    else{xml.WriteAttributeString("t","inlineStr");xml.WriteStartElement("is",Main);xml.WriteElementString("t",Main,v);xml.WriteEndElement();}
    xml.WriteEndElement();
   }
   xml.WriteEndElement();
  }
  Row(1,Fields,false);
  for(int i=0;i<data.Rows.Count;i++)Row(i+2,data.Rows[i].ItemArray.Select(v=>Convert.ToString(v,CultureInfo.InvariantCulture)??""),true);
  xml.WriteEndElement();xml.WriteEndElement();xml.WriteEndDocument();
 }
 static void Pdf(Stream target,DataTable data){
  // PDF 1.4 with standard fonts and a real xref table. No external fonts, active content or attachments.
  using var b=new MemoryStream();var offsets=new List<long>{0};
  void Put(string s)=>b.Write(Encoding.Latin1.GetBytes(s));
  void Obj(int id,string content){if(offsets.Count!=id)throw new InvalidOperationException();offsets.Add(b.Position);Put($"{id} 0 obj\n{content}\nendobj\n");}
  const int per=29;var pages=Math.Max(1,(data.Rows.Count+per-1)/per);
  Put("%PDF-1.4\n%âãÏÓ\n");
  Obj(1,"<< /Type /Catalog /Pages 2 0 R >>");
  Obj(2,$"<< /Type /Pages /Count {pages} /Kids [{string.Join(' ',Enumerable.Range(0,pages).Select(x=>$"{5+x*2} 0 R"))}] >>");
  Obj(3,"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
  Obj(4,"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
  static string Escape(string s)=>s.Replace("\\","\\\\").Replace("(","\\(").Replace(")","\\)");
  for(int p=0;p<pages;p++){
   int id=5+p*2;
   Obj(id,$"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R /F2 4 0 R >> >> /Contents {id+1} 0 R >>");
   var content=new StringBuilder("0.045 0.165 0.28 rg 0 730 595 112 re f\n");
   void T(int x,int y,int size,string text,bool bold=false)=>content.Append($"BT /{(bold?"F2":"F1")} {size} Tf 1 0 0 1 {x} {y} Tm ({Escape(text)}) Tj ET\n");
   content.Append("1 1 1 rg\n");
   T(45,797,13,"NEOS   ·   DEMO   /   AUSWERTUNG",true);
   T(45,761,24,"Jahresaggregate",true);
   content.Append("0.08 0.18 0.28 rg\n");
   T(45,704,10,"Ausschließlich fiktive Daten. Kleine Fallzahlen werden unterdrückt.");
   content.Append("0.88 0.93 0.97 rg 45 665 505 25 re f 0.08 0.18 0.28 rg\n");
   T(56,674,11,"Zeitraum",true);T(195,674,11,"Interventionen",true);T(365,674,11,"Materialeinheiten",true);
   for(int i=p*per,j=0;i<Math.Min((p+1)*per,data.Rows.Count);i++,j++){
    int y=646-j*19;
    if(j%2==0)content.Append($"0.95 0.97 0.99 rg 45 {y-5} 505 17 re f\n");
    content.Append("0.08 0.18 0.28 rg\n");
    T(56,y,10,Convert.ToString(data.Rows[i][0],CultureInfo.InvariantCulture)!);T(195,y,10,Convert.ToString(data.Rows[i][1],CultureInfo.InvariantCulture)!);T(365,y,10,Convert.ToString(data.Rows[i][2],CultureInfo.InvariantCulture)!);
   }
   if(data.Rows.Count==0)T(56,641,11,"Keine freigegebenen Jahresaggregate.");
   T(45,57,9,"Nicht für den klinischen Einsatz.");
   T(455,57,9,$"Seite {p+1} von {pages}");
   string s=content.ToString();Obj(id+1,$"<< /Length {Encoding.Latin1.GetByteCount(s)} >>\nstream\n"+s+"endstream");
  }
  long xref=b.Position;
  Put($"xref\n0 {offsets.Count}\n0000000000 65535 f \n");
  foreach(long off in offsets.Skip(1))Put(off.ToString("D10",CultureInfo.InvariantCulture)+" 00000 n \n");
  Put($"trailer\n<< /Size {offsets.Count} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
  b.Position=0;b.CopyTo(target);
 }
}
