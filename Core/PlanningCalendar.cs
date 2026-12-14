using System.Data;
using System.Globalization;
namespace Neos;

public sealed record AppointmentQuery(string PatientOrCase="",long Area=0,string Status="",long Ward=0,long Staff=0,long Type=0);
public static class PlanningCalendar {
 public static DateOnly Move(DateOnly date,string period,int direction)=>period switch {
  "Monat"=>date.AddMonths(direction),
  "Woche"=>date.AddDays(checked(direction*7)),
  _=>date.AddDays(direction)
 };
 public static DataTable Filter(DataTable appointments,DataTable cases,DataTable patients,AppointmentQuery q){
  var cr=cases.Rows.Cast<DataRow>().ToDictionary(x=>Convert.ToInt64(x["id"]));
  var pr=patients.Rows.Cast<DataRow>().ToDictionary(x=>Convert.ToInt64(x["id"]));
  var result=appointments.Clone();
  static long Key(DataRow? x,string col)=>x is null||x.IsNull(col)?0:Convert.ToInt64(x[col]);
  var cmp=CultureInfo.GetCultureInfo("de-DE").CompareInfo;
  foreach(DataRow r in appointments.Rows){
   var c=cr.GetValueOrDefault(Key(r,"case_id"));var p=pr.GetValueOrDefault(Key(c,"patient_id"));
   if(q.Area!=0&&q.Area!=Key(r,"area_id")||q.Ward!=0&&q.Ward!=Key(c,"ward_id")||
      q.Staff!=0&&q.Staff!=Key(r,"staff_id")||q.Type!=0&&q.Type!=Key(r,"type_id")||
      q.Status.Length!=0&&!Equals(q.Status,r["status"]))continue;
   if(q.PatientOrCase.Trim().Length!=0&&!q.PatientOrCase.Trim().Split(' ',StringSplitOptions.RemoveEmptyEntries).All(t=>
     cmp.IndexOf(Convert.ToString(c?["number"])+" "+Convert.ToString(p?["name"])+" "+Convert.ToString(p?["code"]),t,CompareOptions.IgnoreCase|CompareOptions.IgnoreNonSpace)>=0))continue;
   result.ImportRow(r);
  }
  return result;
 }
 public static string? HolidayLeipzig(DateOnly day){
  string? fixedDay=(day.Month,day.Day) switch {
   (1,1)=>"Neujahr",(5,1)=>"Tag der Arbeit",(10,3)=>"Tag der Deutschen Einheit",
   (10,31)=>"Reformationstag",(12,25)=>"1. Weihnachtstag",(12,26)=>"2. Weihnachtstag",_=>null};
  if(fixedDay is not null)return fixedDay;
  if(day.Month==11&&day.Day is >=16 and <=22&&day.DayOfWeek==DayOfWeek.Wednesday)return "Buß- und Bettag";
  if(day.Month is <3 or >6||day.Year<1583)return null;
  int year=day.Year,a=year%19,b=year/100,c=year%100,d=b/4,e=b%4,f=(b+8)/25,g=(b-f+1)/3,h=(19*a+b-d-g+15)%30,i=c/4,k=c%4,l=(32+2*e+2*i-h-k)%7,m=(a+11*h+22*l)/451;
  int value=h+l-7*m+114;var easter=new DateOnly(year,value/31,value%31+1);
  return (day.DayNumber-easter.DayNumber) switch{-2=>"Karfreitag",1=>"Ostermontag",39=>"Christi Himmelfahrt",50=>"Pfingstmontag",_=>null};
 }
}
