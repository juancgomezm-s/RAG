using Rag.Core;
using System.Text.Json;

var report=Wire.Decode<PdfFigureReport>(File.ReadAllText(args[0]));
var checks=new List<object>();
void Check(string name,bool pass){checks.Add(new{name,pass});if(!pass)throw new Exception(name);Console.WriteLine("PASS "+name);}
bool Reject(PdfFigureReport value){try{PdfFigureEvidenceStore.Validate(value,value.SourceSha256);return false;}catch(InvalidOperationException){return true;}}
PdfFigureEvidenceStore.Validate(report,report.SourceSha256);
Check("mask-bitmap-and-omission-accepted",report.Figures.Count==1&&report.Omissions is {Count:1});
var omission=report.Omissions![0];
Check("omission-has-exact-page-and-reason",omission.Page==1&&omission.Reason=="bitmap-unavailable");
Check("legacy-report-without-optional-omissions",!Reject(report with{Omissions=null}));
Check("roundtrip-keeps-coverage",Wire.Decode<PdfFigureReport>(Wire.Encode(report)).Omissions?.Count==1);
Check("unknown-omission-reason-rejected",Reject(report with{Omissions=[omission with{Reason="invented"}]}));
Check("ambiguous-region-rejected",Reject(report with{Omissions=[omission with{Region=[0,0,double.NaN,20]}]}));
Check("outside-page-rejected",Reject(report with{Omissions=[omission with{Region=[0,0,omission.PageWidth+1,20]}]}));
Check("omission-does-not-become-a-figure",PdfFigureEvidenceStore.Select(report,1,"Control Mascara").All(f=>f.Id!=omission.Id));
Check("duplicate-occurrence-rejected",Reject(report with{Omissions=[omission,omission]}));
Check("figure-and-omission-identity-cannot-collide",Reject(report with{Omissions=[omission with{Id=report.Figures[0].Id}]}));
Check("omission-count-is-bounded",Reject(report with{Omissions=Enumerable.Range(0,129).Select(i=>omission with{Id="missing-"+i}).ToList()}));
if(args.Length>2){var trial=Wire.Decode<PdfFigureReport>(File.ReadAllText(args[2]));PdfFigureEvidenceStore.Validate(trial,trial.SourceSha256);Check("authorized-trial-partial-contract",trial.Omissions is {Count:>0}&&trial.Figures.Count>0);}
File.WriteAllText(args[1],JsonSerializer.Serialize(new{passed=checks.Count,checks},new JsonSerializerOptions{WriteIndented=true}));
