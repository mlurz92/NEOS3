using System.Data;
using System.Globalization;
namespace Neos;

public sealed record GridChange(long? Id,long Revision,Dictionary<string,string?> Values);
/// <summary>Converts a presentation row to an isolated, revision-bound write request.</summary>
public static class GridDraft {
 public static Dictionary<string,string?> Values(Sheet sheet,DataRow row)=>sheet.Fields.ToDictionary(f=>f.Key,
   f=>row.Table.Columns.Contains(f.Key)&&!row.IsNull(f.Key)?Convert.ToString(row[f.Key],CultureInfo.InvariantCulture):null);
 public static GridChange? Capture(Sheet sheet,DataRow row,string field,string? value){
   if(!sheet.Fields.Any(f=>f.Key==field))throw new ArgumentException("Diese Spalte ist nicht bearbeitbar.");
   var values=Values(sheet,row);
   long id=Convert.ToInt64(row["id"],CultureInfo.InvariantCulture),rev=Convert.ToInt64(row["rev"],CultureInfo.InvariantCulture);
   if(id>0&&string.Equals(values[field]?.Trim()??"",value?.Trim()??"",StringComparison.Ordinal))return null;
   values[field]=value;
   if(id==0&&sheet.Fields.Any(f=>!f.Optional&&string.IsNullOrWhiteSpace(values[f.Key])))return null;
   return new GridChange(id==0?null:id,rev,values);
 }
}
