using Rag.Core;
using Rag.Web;
using System.Text;

// All records are invented in memory. No PDF, database, trace or user document is read.
var checks=0;
void Check(string name,bool pass){if(!pass)throw new InvalidOperationException(name);checks++;Console.WriteLine("PASS "+name);}
var title=new PdfLayoutBlock("title","SYNTHETIC ITEM 30",0,Encoding.UTF8.GetByteCount("SYNTHETIC ITEM 30"),[245,26,258,185],"native-text");
var page=new PdfLayoutPage(2,300,300,title.Text,[title]);
PdfFigure Picture(string id,double[] region,string color)=>new(id,2,region,300,300,"","synthetic",Wire.Hash(color),"");
var item=Picture("item",[80,75,200,195],"invented-red");
var logo=Picture("logo",[182,26,207,51],"invented-gray");
var report=new PdfFigureReport("docling-pdf-figures/1",Wire.Hash("invented-document"),[logo,item],"Synthetic geometry only; no image-byte claims") {LayoutVersion=PdfCatalogLayout.Version,LayoutPages=[page]};
PdfCatalogLayout.Validate(report);
PdfCatalogSelection Select(PdfFigureReport r,string? query=null)=>PdfCatalogLayout.Select(r,2,query??title.Text,page.Text);
Check("vertical-title-selects-isolated-lateral-item",Select(report).Figures.Single().Id=="item");
Check("repeated-logo-is-not-the-item",Select(report).Figures.Single().Sha256==item.Sha256);
Check("ambiguous-lateral-images-abstain",Select(report with{Figures=[logo,item,Picture("other",[50,80,70,190],"invented-other")]}).Figures.Count==0);
Check("incomplete-name-has-no-invented-image",Select(report,"SYNTHETIC").Figures.Count==0);
Check("unknown-name-has-no-image",Select(report,"MISSING ITEM").Figures.Count==0);
Check("missing-item-does-not-use-logo",Select(report with{Figures=[logo]}).Figures.Count==0);
var horizontal=report with{LayoutPages=[page with{Blocks=[title with{Kind="heading",Region=[90,30,190,45]}]}]};
Check("horizontal-layout-regression",Select(horizontal).Figures.Single().Id=="item");
var next=report with{LayoutPages=[page with{Page=3}],Figures=[item with{Page=3,Sha256=Wire.Hash("invented-blue")}]};
var updated=PdfCatalogLayout.Select(next,3,title.Text,page.Text);
Check("new-page-keeps-own-image",updated.Figures.Single().Page==3&&updated.Figures.Single().Sha256!=item.Sha256);

var temp=Path.GetFullPath(Path.GetTempPath());
var root=Path.Combine(temp,"rag-points-pilot-"+Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);var marker=Path.Combine(root,"demo.marker");File.WriteAllText(marker,PointsDemoHost.Marker);
var config=Path.Combine(root,"demo.json");
var options=new PointsDemoOptions("points-demo/1","synthetic-http-memory",root,5194,"cliente",1,Guid.NewGuid().ToString());
try{
 File.WriteAllText(config,Wire.Encode(options));
 Check("demo-accepts-current-os-temp-root",PointsDemoHost.Load(config).Root==root);
 var outside=temp.TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)+"-outside"+Path.DirectorySeparatorChar+Path.GetFileName(root);
 File.WriteAllText(config,Wire.Encode(options with{Root=outside}));
 bool rejected=false;try{PointsDemoHost.Load(config);}catch(InvalidOperationException){rejected=true;}
 Check("demo-rejects-temp-prefix-sibling",rejected);
 File.WriteAllText(config,Wire.Encode(options));File.Move(marker,marker+".saved");
 try{rejected=false;try{PointsDemoHost.Load(config);}catch(IOException){rejected=true;}Check("demo-still-requires-synthetic-marker",rejected);}
 finally{File.Move(marker+".saved",marker);}
}finally{
 Wire.Require(Paths.Within(root,temp)&&File.ReadAllText(marker)==PointsDemoHost.Marker,"Refuse cleanup outside owned synthetic root");
 Paths.NoLinks(root);Directory.Delete(root,true);
}
Console.WriteLine($"Passed {checks} checks; no services, models or databases started.");
