using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Rag.Core;
using Rag.Web;

// Own PDFs; no engine, extraction, network provider or user data. Allocation != private peak.
internal static class SourcePageVersionChecks
{
    const int Limit=32*1024*1024,Large=31*1024*1024;
    static string Hash(string p)=>Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(p)));
    internal static void UseLargeOriginal(string root)
    {
        var p=Path.Combine(root,"proof/original.pdf");WriteLargePdf(p,Large);
        var json=Path.Combine(root,"pages.json");var config=Wire.Decode<SourcePageConfiguration>(File.ReadAllText(json));
        File.WriteAllText(json,Wire.Encode(config with{OriginalSha256=Hash(p)}));
    }
    // Five pages plus an unused stream object. Offsets and xref are computed from actual bytes.
    static void WriteLargePdf(string path,int payloadBytes)
    {
        using var f=new FileStream(path,FileMode.Create,FileAccess.Write,FileShare.None);
        void Text(string t){f.Write(Encoding.ASCII.GetBytes(t));}
        Text("%PDF-1.4\n% Own synthetic large original\n");var offsets=new List<long>{0};
        void Obj(int n,string body){offsets.Add(f.Position);Text($"{n} 0 obj\n{body}\nendobj\n");}
        Obj(1,"<< /Type /Catalog /Pages 2 0 R >>");Obj(2,"<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R 6 0 R 7 0 R] /Count 5 >>");
        for(var n=3;n<=7;n++)Obj(n,"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 300] /Resources << >> >>");
        offsets.Add(f.Position);Text($"8 0 obj\n<< /Length {payloadBytes} >>\nstream\n");
        var block=Enumerable.Repeat((byte)'x',16384).ToArray();for(var left=payloadBytes;left>0;left-=Math.Min(block.Length,left))f.Write(block,0,Math.Min(block.Length,left));
        Text("\nendstream\nendobj\n");var xref=f.Position;Text("xref\n0 9\n0000000000 65535 f \n");foreach(var n in offsets.Skip(1))Text(n.ToString("D10")+" 00000 n \n");Text($"trailer\n<< /Size 9 /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
    }
    static Action Validator(LocalWorkbench w)=>typeof(LocalWorkbench).GetMethod("RequireOriginalPageVersion",BindingFlags.Instance|BindingFlags.NonPublic)!.CreateDelegate<Action>(w);
    static bool Reject(Action action){try{action();return false;}catch(Exception e)when(e is InvalidOperationException or IOException or UnauthorizedAccessException){return true;}}
    sealed record Measurement(long AllocatedBytes,long PrivateBefore,long PrivateAfter,long WorkingSetBefore,long WorkingSetAfter,long GcCommittedBefore,long GcCommittedAfter,int Gen2Collections,double ElapsedMs);
    static Measurement Measure(Action action,int count)
    {
        using var p=Process.GetCurrentProcess();p.Refresh();var pb=p.PrivateMemorySize64;var wb=p.WorkingSet64;var gb=GC.GetGCMemoryInfo().TotalCommittedBytes;var gen=GC.CollectionCount(2);var a=GC.GetAllocatedBytesForCurrentThread();var sw=Stopwatch.StartNew();
        for(var i=0;i<count;i++)action();sw.Stop();var allocated=GC.GetAllocatedBytesForCurrentThread()-a;p.Refresh();
        return new(allocated,pb,p.PrivateMemorySize64,wb,p.WorkingSet64,gb,GC.GetGCMemoryInfo().TotalCommittedBytes,GC.CollectionCount(2)-gen,sw.Elapsed.TotalMilliseconds);
    }
    internal static async Task Run(string root)
    {
        if(Directory.Exists(root))throw new Exception("Fresh output required");Directory.CreateDirectory(root);var rows=new List<object>();var failures=0;
        void Check(string n,bool ok){rows.Add(new{name=n,pass=ok});File.WriteAllText(Path.Combine(root,"checks.json"),Wire.Encode(rows));Console.WriteLine((ok?"PASS ":"FAIL ")+n);if(!ok)failures++;}
        var work=Path.Combine(root,"work");var small=Path.Combine(work,"small");var large=Path.Combine(work,"large");await Fixture.Seed(small);await Fixture.Seed(large);UseLargeOriginal(large);
        var smallWork=Fixture.Work(small,"lexical");var largeWork=Fixture.Work(large,"lexical");var smallCheck=Validator(smallWork);var largeCheck=Validator(largeWork);var file=Path.Combine(large,"proof/original.pdf");
        var expected=Hash(file);var bytes=new FileInfo(file).Length;Check("large-synthetic-PDF-within-original-limit",bytes>30*1024*1024&&bytes<Limit);
        smallCheck();largeCheck();var smallMeasure=Measure(smallCheck,4);var largeMeasure=Measure(largeCheck,4);
        var smallResult=await smallWork.ProductSearchAsync("Luminara",default);var smallCite=smallResult.Citations.First();
        Action SmallFigure=()=>{_=smallWork.SourcePageFigureBytes(smallCite.ResultId,smallCite.Id,4,"exact",default);};SmallFigure();var smallFigureMeasure=Measure(SmallFigure,4);
        var result=await largeWork.ProductSearchAsync("Luminara",default);var cite=result.Citations.First();
        Action Figure=()=>{var b=largeWork.SourcePageFigureBytes(cite.ResultId,cite.Id,4,"exact",default,expected);if(!b.SequenceEqual(Fixture.Png))throw new Exception("Figure changed");};Figure();var figureMeasure=Measure(Figure,4);
        File.WriteAllText(Path.Combine(root,"measurements.json"),Wire.Encode(new{fileBytes=bytes,iterations=4,small=smallMeasure,large=largeMeasure,figure=figureMeasure,smallFigure=smallFigureMeasure,forcedGc=false,realInferenceCalls=0,method="GC.GetAllocatedBytesForCurrentThread; process samples are not peaks"}));
        Check("repeated-original-validation-not-file-sized-allocation",largeMeasure.AllocatedBytes<256*1024&&largeMeasure.AllocatedBytes<bytes/16);
        Check("allocation-does-not-scale-with-original-length",largeMeasure.AllocatedBytes<=smallMeasure.AllocatedBytes+64*1024);
        Check("full-figure-route-does-not-materialize-original",figureMeasure.AllocatedBytes<bytes/2&&figureMeasure.AllocatedBytes<=smallFigureMeasure.AllocatedBytes+256*1024&&result.SourcePage?.Origin?.SourceSha256==expected);
        var stamp=File.GetLastWriteTimeUtc(file);using(var f=new FileStream(file,FileMode.Open,FileAccess.Write,FileShare.None)){f.Position=200;f.WriteByte((byte)'z');}File.SetLastWriteTimeUtc(file,stamp);
        Check("same-length-tamper-with-restored-mtime-is-rejected",Reject(largeCheck));Check("tampered-original-blocks-figure-and-citation",Reject(Figure)&&Reject(()=>largeWork.SourcePageCitation(cite.ResultId,cite.Id,4,default,expected)));
        UseLargeOriginal(large);largeWork.ConfigureSourcePages(Path.Combine(large,"pages.json"));largeCheck();Check("restored-identical-bytes-validate",Hash(file)==expected);
        using(var writer=new FileStream(file,FileMode.Open,FileAccess.Write,FileShare.ReadWrite))Check("active-writer-rejected-by-original-file-share",Reject(largeCheck));largeCheck();
        foreach(var item in new[]{("empty",Array.Empty<byte>()),("short",Encoding.ASCII.GetBytes("%PDF")),("wrong-header",Encoding.ASCII.GetBytes("PNG-not-PDF"))})
        {File.WriteAllBytes(file,item.Item2);Check("invalid-original-rejected-"+item.Item1,Reject(largeCheck));}
        using(var f=new FileStream(file,FileMode.Create,FileAccess.Write,FileShare.None)){f.Write("%PDF-"u8);f.SetLength(Limit+1L);}Check("above-32MiB-rejected",Reject(largeCheck));
        using(var f=new FileStream(file,FileMode.Create,FileAccess.Write,FileShare.None)){f.Write("%PDF-"u8);f.SetLength(Limit);}
        var boundary=Wire.Decode<SourcePageConfiguration>(File.ReadAllText(Path.Combine(large,"pages.json"))) with{OriginalSha256=Hash(file)};
        File.WriteAllText(Path.Combine(large,"boundary.json"),Wire.Encode(boundary));largeWork.ConfigureSourcePages(Path.Combine(large,"boundary.json"));largeCheck();Check("exact-32MiB-budget-keeps-existing-acceptance",new FileInfo(file).Length==Limit);
        var streamMethod=typeof(LocalWorkbench).GetMethod("RequireOriginalPageStreamVersion",BindingFlags.Static|BindingFlags.NonPublic);
        Check("bounded-stream-validation-contract-present",streamMethod is not null);
        if(streamMethod is not null)
        {
            var validate=streamMethod.CreateDelegate<Action<Stream,string>>();var body=Fixture.Pdf("small");var digest=Convert.ToHexStringLower(SHA256.HashData(body));
            using(var shortReads=new Probe(body,maxRead:2)){validate(shortReads,digest);Check("short-reads-accumulate-PDF-header-and-full-digest",shortReads.BytesRead==body.Length&&shortReads.MaximumRequested<=16384);}
            using(var counted=new Probe(body)){validate(counted,digest);Check("requests-are-bounded-to-16KiB",counted.MaximumRequested<=16384);}
            foreach(var mode in new[]{"truncate","grow","same-length-change","length-after-read"})
            {using var changed=new Probe(body,mode:mode,maxRead:17);Check("mid-read-change-rejected-"+mode,Reject(()=>validate(changed,digest)));}
            var badHeader=Encoding.ASCII.GetBytes("not-a-pdf-but-its-digest-matches");using(var invalid=new Probe(badHeader)){Check("header-is-required-even-with-matching-digest",Reject(()=>validate(invalid,Convert.ToHexStringLower(SHA256.HashData(badHeader)))));}
            using(var oversized=new Probe(body,mode:"over-limit")){Check("declared-over-limit-rejected-before-reading",Reject(()=>validate(oversized,digest))&&oversized.BytesRead==0);}
            using(var wrong=new Probe(body)){Check("wrong-digest-rejected-after-complete-read",Reject(()=>validate(wrong,new string('f',64)))&&wrong.BytesRead==body.Length);}
        }
        UseLargeOriginal(large);largeWork.ConfigureSourcePages(Path.Combine(large,"pages.json"));
        var unsafeConfig=Wire.Decode<SourcePageConfiguration>(File.ReadAllText(Path.Combine(large,"pages.json")));File.WriteAllText(Path.Combine(large,"escape.json"),Wire.Encode(unsafeConfig with{OriginalFile="../outside.pdf"}));Check("configured-path-escape-still-rejected",Reject(()=>largeWork.ConfigureSourcePages(Path.Combine(large,"escape.json"))));largeWork.ConfigureSourcePages(Path.Combine(large,"pages.json"));
        new Workspace(Path.Combine(large,"state")).SetDocumentLibraryAccess("cards","catalogo.md",false);
        Check("revocation-still-denies-figure-and-citation",Reject(Figure)&&Reject(()=>largeWork.SourcePageCitation(cite.ResultId,cite.Id,4,default,expected)));
        Check("revoked-query-has-no-figure",(await largeWork.ProductSearchAsync("Luminara",default)).SourcePage?.Citation is null);
        File.WriteAllText(Path.Combine(root,"result.json"),Wire.Encode(new{passed=rows.Count-failures,total=rows.Count,failures,realInferenceCalls=0,synthetic=true}));if(failures>0)Environment.ExitCode=1;
    }
    sealed class Probe(byte[] body,string mode="normal",int maxRead=int.MaxValue):Stream
    {
        int position;bool touched;public int MaximumRequested,BytesRead;
        public override long Length=>mode=="over-limit"?Limit+1L:mode=="length-after-read"&&position==body.Length?body.Length+1L:body.Length;
        public override int Read(Span<byte> buffer)
        {
            MaximumRequested=Math.Max(MaximumRequested,buffer.Length);
            if(mode=="truncate"&&position>=17)return 0;
            if(position==body.Length){if(mode=="grow"&&!touched){touched=true;buffer[0]=1;BytesRead++;return 1;}return 0;}
            var n=Math.Min(Math.Min(buffer.Length,maxRead),body.Length-position);body.AsSpan(position,n).CopyTo(buffer);if(mode=="same-length-change"&&position>=17)buffer[0]^=1;position+=n;BytesRead+=n;return n;
        }
        public override int Read(byte[] buffer,int offset,int count)=>Read(buffer.AsSpan(offset,count));public override bool CanRead=>true;public override bool CanSeek=>true;public override bool CanWrite=>false;public override long Position{get=>position;set=>throw new NotSupportedException();}
        public override void Flush()=>throw new NotSupportedException();public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();public override void SetLength(long value)=>throw new NotSupportedException();public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }
}
