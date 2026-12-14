using System.Data;
using System.Globalization;
using System.Text;
namespace Neos;

/// <summary>A revision-bound replacement of approved fields in one persisted row.</summary>
public sealed record BatchRow(long Id,long Revision,Dictionary<string,string?> Values);
public sealed record PastePlan(BatchRow[] Apply,BatchRow[] Undo);
public static class TableBatch {
 public const int Limit=40;
 public static bool PasterField(Field f)=>f.Kind!=Kind.Link && f.Key is not ("code" or "name" or "number" or "monday" or "udi" or "lot");
 public static PastePlan Plan(Sheet table,IReadOnlyList<DataRow> rows,IReadOnlyList<Field> columns,string clipboard){
  var input=Parse(clipboard);
  if(input.Count>rows.Count||input[0].Length>columns.Count)throw new ArgumentException("Der Tabellenblock passt nicht in vorhandene Zielzellen.");
  var fields=columns.Take(input[0].Length).ToArray();
  if(fields.Any(f=>!table.Fields.Contains(f)||!PasterField(f))||fields.Select(f=>f.Key).Distinct().Count()!=fields.Length)
   throw new ArgumentException("Identität, Zuordnungen oder gekennzeichnete Felder bitte einzeln bearbeiten.");
  List<BatchRow> apply=[];List<BatchRow> rollback=[];
  for(int i=0;i<input.Count;i++){
   var row=rows[i];long id=Convert.ToInt64(row["id"]), rev=Convert.ToInt64(row["rev"]);
   if(id<=0||rev<=0)throw new ArgumentException("Nur bereits gespeicherte Zeilen einfügen.");
   var before=GridDraft.Values(table,row);Dictionary<string,string?> a=[],u=[];
   for(int j=0;j<fields.Length;j++){
    var field=fields[j];string val=input[i][j];
    if(string.Equals(before[field.Key]?.Trim()??"", val.Trim(),StringComparison.Ordinal))continue;
    a[field.Key]=val;u[field.Key]=before[field.Key];
   }
   if(a.Count>0){apply.Add(new(id,rev,a));rollback.Add(new(id,checked(rev+1),u));}
  }
  return new(apply.ToArray(),rollback.ToArray());
 }
 public static IReadOnlyList<string[]> Parse(string value){
  if(value.Length is 0 or >36_000)throw new ArgumentException("Zwischenablage ist leer oder der Block ist zu groß.");
  List<string[]> table=[];List<string> line=[];var field=new StringBuilder();bool quoted=false;bool ended=false;bool start=true;
  void EndField(){line.Add(field.ToString());field.Clear();ended=false;start=true;if(line.Count>16)throw new ArgumentException("Höchstens 16 Spalten je Anlageblock.");}
  void EndLine(){EndField();table.Add(line.ToArray());line.Clear();if(table.Count>Limit)throw new ArgumentException("Höchstens 40 Zeilen pro Einfügeschritt.");}
  bool endedLine=false;
  for(int j=0;j<value.Length;j++){
   char c=value[j];endedLine=false;
   if(quoted){
    if(c=='"'){
     if(j+1<value.Length&&value[j+1]=='"'){field.Append('"');j++;}
     else {quoted=false;ended=true;}
    } else field.Append(c);
   } else if(c=='\t')EndField();
   else if(c is '\r' or '\n'){if(c=='\r'&&j+1<value.Length&&value[j+1]=='\n')j++;EndLine();endedLine=true;}
   else if(ended)throw new ArgumentException("Ungültiges Ende eines zitierten Tabellenfelds.");
   else if(c=='"'&&start){quoted=true;start=false;}
   else {field.Append(c);start=false;}
   if(field.Length>4000)throw new ArgumentException("Eine Zelle ist zu lang.");
  }
  if(quoted)throw new ArgumentException("Ein Tabellenfeld wurde nicht geschlossen.");
  if(!endedLine)EndLine();
  if(table.Count==0||table.Any(r=>r.Length!=table[0].Length))throw new ArgumentException("Der Einfügeblock muss rechteckig sein.");
  return table;
 }
}
