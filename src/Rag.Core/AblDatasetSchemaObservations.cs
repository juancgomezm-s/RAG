using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
namespace Rag.Core;

public sealed record AblNativeField(string Name,string Type,int Extent);
public sealed record AblNativeBufferShape(string Name,List<AblNativeField> Fields);
public sealed record AblEffectiveFieldPair(string Buffer,string Field,string SourceTable,string SourceField,string Mapping);
public sealed record AblEffectiveSourceMap(string Buffer,string BufferInstance,string SourceInstance,string State,
    string AttachedPairlistState,List<AblEffectiveFieldPair> Pairs);
public sealed record AblDatasetSchemaProof(string State,string SchemaSha256,string CatalogueSha256,
    List<AblDatasetDeclarationOrigin> Declarations,List<AblInstanceStage> Stages,List<AblEffectiveSourceMap> SourceMaps,
    List<string> Limits)
{
    public string? DefinitionSchemaSha256 {get;init;}
    public string? CalleeSchemaSha256 {get;init;}
    public List<AblNativeBufferShape> Buffers {get;init;}=[];
}

internal static class AblDatasetSchemaObservations
{
    sealed record Buffer(int Ordinal,string Name,string Handle,List<AblNativeField> Fields,string Source,string Complete,string Attached);
    sealed record Shape(string Dataset,string Handle,List<Buffer> Buffers,string Canonical,string XmlSha256);
    sealed record Event(string Phase,string Owner,string Dataset,string Stem,int Line);
    static readonly Regex Probe=new(@"\bRAGSHAPE\s+RAGSHAPE\|(?<phase>caller|callee|definition)\|(?<owner>\d+)\|(?<ds>\d+)\|(?<sequence>\d+)\|(?<stem>shape-[a-zA-Z0-9]+-[a-z]+-\d+-\d+-\d+)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100));
    static string Sha(byte[] b)=>Convert.ToHexStringLower(SHA256.HashData(b));
    static void Need(bool condition)=>Wire.Require(condition,"Esquema/mapa DATASET no verificable: evidencia, contexto, buffer o catálogo incompatible.");
    static bool Name(string s)=>s.Length is >0 and <=64&&s.All(c=>char.IsAsciiLetterOrDigit(c)||c is '_' or '-');
    static string Canonical(byte[] xml)
    {
        Need(xml.Length is >0 and <=131072);
        using var stream=new MemoryStream(xml);using var reader=XmlReader.Create(stream,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=131072});
        var doc=XDocument.Load(reader);XNamespace xsd="http://www.w3.org/2001/XMLSchema";
        Need(doc.Root?.Name==xsd+"schema"&&doc.Descendants().Count()<=4000&&doc.Descendants().All(e=>e.Ancestors().Count()<=32
            &&e.Name!=xsd+"import"&&e.Name!=xsd+"include"&&e.Name!=xsd+"redefine"&&!e.Attributes().Any(a=>a.Name.LocalName=="schemaLocation")));
        XElement Normalize(XElement e)=>new(e.Name,e.Attributes().OrderBy(a=>a.Name.ToString(),StringComparer.Ordinal).Select(a=>new XAttribute(a)),e.Nodes().Where(n=>n is not XText t||!string.IsNullOrWhiteSpace(t.Value)).Select(n=>n is XElement child?(object)Normalize(child):n));
        return Normalize(doc.Root!).ToString(SaveOptions.DisableFormatting);
    }
    internal static bool Compatible(byte[] a,byte[] b)=>Canonical(a)==Canonical(b);
    static Shape ReadShape(Event e,string session,Func<AblQueryArtifact,int,byte[]> read,IReadOnlyDictionary<string,string> pins)
    {
        byte[] File(string suffix){var path="capture/"+e.Stem+suffix;Need(pins.TryGetValue(path,out var hash));return read(new(path,hash!),131072);}
        var xml=File(".xsd");var canonical=Canonical(xml);var raw=File(".txt");
        var lines=new UTF8Encoding(false,true).GetString(raw).Replace("\r","").TrimEnd('\n').Split('\n');Need(lines.Length is >1 and <=1024&&lines[^1]=="COMPLETE=YES");
        Need(lines[0]=="SESSION|"+session);
        var head=lines[1].Split('|');Need(head.Length==4&&head[0]=="DATASET"&&Name(head[1])&&head[2]==e.Dataset&&int.TryParse(head[3],out var count)&&count is >0 and <=16);
        var buffers=new List<Buffer>();int i=2;
        while(i<lines.Length-1){var row=lines[i++].Split('|');Need(row.Length==5&&row[0]=="BUFFER"&&int.Parse(row[1])==buffers.Count+1&&Name(row[2])&&ulong.TryParse(row[3],out _)&&int.TryParse(row[4],out var fields)&&fields is >0 and <=256);
            var fieldList=new List<AblNativeField>();for(int f=0;f<int.Parse(row[4]);f++){Need(i<lines.Length-1);var field=lines[i++].Split('|');Need(field.Length==6&&field[0]=="FIELD"&&field[1]==row[1]&&int.Parse(field[2])==f+1&&Name(field[3])&&Name(field[4])&&int.TryParse(field[5],out var extent)&&extent is >=0 and <=4096);fieldList.Add(new(field[3],field[4].ToUpperInvariant(),int.Parse(field[5])));}
            Need(fieldList.Select(f=>f.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==fieldList.Count&&i<lines.Length-1);var map=lines[i++].Split('|');Need(map.Length==5&&map[0]=="MAP"&&map[1]==row[1]);
            buffers.Add(new(int.Parse(row[1]),row[2],row[3],fieldList,map[2],map[3],map[4]));
        }
        Need(buffers.Count==int.Parse(head[3])&&buffers.Select(b=>b.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count()==buffers.Count);
        XNamespace ns="http://www.w3.org/2001/XMLSchema";var root=XDocument.Parse(canonical).Root!;
        var dataset=root.Elements(ns+"element").Single();Need((string?)dataset.Attribute("name")==head[1]);
        var tables=dataset.Element(ns+"complexType")!.Element(ns+"sequence")!.Elements(ns+"element").ToList();Need(tables.Count==buffers.Count);
        var types=new Dictionary<string,string>{{"int","INTEGER"},{"long","INT64"},{"string","CHARACTER"},{"decimal","DECIMAL"},{"date","DATE"},{"dateTime","DATETIME"},{"boolean","LOGICAL"},{"base64Binary","RAW"}};
        for(int t=0;t<tables.Count;t++){Need((string?)tables[t].Attribute("name")==buffers[t].Name);var fs=tables[t].Element(ns+"complexType")!.Element(ns+"sequence")!.Elements(ns+"element").ToList();Need(fs.Count==buffers[t].Fields.Count);
            for(int f=0;f<fs.Count;f++){var metadata=buffers[t].Fields[f];var type=((string?)fs[f].Attribute("type")??"").Split(':').Last();var declared=fs[f].Attributes().SingleOrDefault(a=>a.Name.LocalName=="dataType")?.Value.ToUpperInvariant();Need((string?)fs[f].Attribute("name")==metadata.Name&&metadata.Extent==0&&(declared==metadata.Type||types.GetValueOrDefault(type)==metadata.Type));}}
        return new(head[1],head[2],buffers,canonical,Sha(xml));
    }
    internal static AblDatasetSchemaProof Read(AblObservedCall call,AblInstanceSite site,string datasetName,string session,byte[] trace,Snapshot snapshot,Workspace workspace,
        string includeMapId,IReadOnlyDictionary<string,string> pins,Func<AblQueryArtifact,int,byte[]> read,Func<string,string> identity)
    {
        var proof=call.Instance!;var physical=new UTF8Encoding(false,true).GetString(trace).Split('\n');var lines=physical.Select(l=>l.TrimEnd('\r')).ToArray();
        var events=lines.Select((line,i)=>(Match:Probe.Match(line),Line:i)).Where(x=>x.Match.Success).Select(x=>new Event(x.Match.Groups["phase"].Value,x.Match.Groups["owner"].Value,x.Match.Groups["ds"].Value,x.Match.Groups["stem"].Value,x.Line)).ToList();
        Event One(string phase,Func<Event,bool> predicate){var found=events.Where(e=>e.Phase==phase&&predicate(e)).ToList();Need(found.Count==1);return found[0];}
        var creation=proof.Stages.Single(s=>s.Kind=="CreationRun").TraceLine-1;var creationReturn=proof.Stages.Single(s=>s.Kind=="CreationReturn").TraceLine-1;
        var before=proof.Stages.Single(s=>s.Kind=="BeforeDispatch").TraceLine-1;var entry=proof.Stages.Single(s=>s.Kind=="CalleeEntry").TraceLine-1;var returned=proof.Stages.Single(s=>s.Kind=="NativeReturn").TraceLine-1;
        var definition=One("definition",e=>e.Line>creation&&e.Line<creationReturn&&identity(e.Owner)==proof.ReceiverInstance);
        var caller=One("caller",e=>e.Line<before&&e.Line>=before-6&&identity(e.Owner)==proof.OwnerInstance&&identity(e.Dataset)==proof.DatasetInstance);
        var callee=One("callee",e=>e.Line>entry&&e.Line<returned&&identity(e.Owner)==proof.ReceiverInstance&&identity(e.Dataset)==proof.DatasetInstance);
        foreach(var e in new[]{definition,caller,callee}){Need(e.Stem=="shape-"+session+"-"+e.Phase+"-"+e.Owner+"-"+e.Dataset+"-"+e.Stem.Split('-')[^1]
            &&e.Line>0&&e.Line+1<lines.Length&&lines[e.Line-1].Contains("4GLTRACE       Run qa-dataset-probe.p ",StringComparison.Ordinal)
            &&lines[e.Line+1].EndsWith("4GLTRACE       Return from Main Block [qa-dataset-probe.p]",StringComparison.Ordinal));}
        foreach(var e in new[]{definition,caller,callee}){
            var path=e.Phase=="caller"?site.Caller:site.Target;var routine=e.Phase=="definition"?"Main Block":site.Routine;
            var expectedCall="RUN qa-dataset-probe.p(INPUT qaSchemaHandle, INPUT \""+e.Phase+"\", INPUT THIS-PROCEDURE, INPUT qaSequence).";
            Need(pins.TryGetValue("capture/"+path+".debug",out var debugHash));
            var listing=Encoding.Latin1.GetString(read(new("capture/"+path+".debug",debugHash!),262144)).Replace("\r","").Split('\n');
            var matches=listing.Select(l=>Regex.Match(l,@"^\s*(\d+)   (.*)$",RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100))).Where(m=>m.Success&&m.Groups[2].Value.Trim()==expectedCall).ToList();Need(matches.Count==1);
            Need(lines[e.Line-1].EndsWith("["+routine+" - "+path+" @ "+matches[0].Groups[1].Value+"]",StringComparison.Ordinal));
            Need(pins.TryGetValue("source/"+path,out var sourceHash));var source=Encoding.Latin1.GetString(read(new("source/"+path,sourceHash!),65536)).Replace("\r","").Split('\n');
            var hits=source.Select((l,n)=>(l,n)).Where(x=>x.l.Trim()==expectedCall).ToList();Need(hits.Count==1&&hits[0].n>=2
                &&source[hits[0].n-1].Trim()=="qaSchemaHandle = DATASET "+datasetName+":HANDLE."&&source[hits[0].n-2].Trim()=="qaSequence = qaSequence + 1.");
        }
        var expected=ReadShape(definition,session,read,pins);var actual=ReadShape(caller,session,read,pins);var inside=ReadShape(callee,session,read,pins);
        Need(actual.Handle==caller.Dataset&&inside.Handle==callee.Dataset&&actual.Canonical==inside.Canonical);
        var declarationA=workspace.ObservedDatasetDeclaration(includeMapId,site.Caller,actual.Dataset);var declarationB=workspace.ObservedDatasetDeclaration(includeMapId,site.Target,expected.Dataset);
        Need(declarationA is not null&&declarationB is not null&&declarationA.Tables.SequenceEqual(actual.Buffers.Select(b=>b.Name),StringComparer.OrdinalIgnoreCase)&&declarationB.Tables.SequenceEqual(expected.Buffers.Select(b=>b.Name),StringComparer.OrdinalIgnoreCase));
        string DeclarationKey(AblDatasetDeclarationOrigin d)=>Wire.Hash(Wire.Encode(d.Origins.Select(o=>new{o.SourceUnitPath,o.SourceSha256,o.SourceByteOffset,o.VirtualLength})));
        Need(DeclarationKey(declarationA!)==DeclarationKey(declarationB!));
        var schemaEntry=snapshot.Entries.Single(e=>e.Sha256==snapshot.Profile.SchemaVersion&&e.Path.EndsWith(".df",StringComparison.OrdinalIgnoreCase));var catalog=new AblSchemaAnalyzer().Analyze(snapshot,schemaEntry);Need(catalog.Complete);
        var pairs=new List<AblEffectiveSourceMap>();
        foreach(var b in inside.Buffers){var other=actual.Buffers.Single(x=>x.Name==b.Name);Need(other.Handle==b.Handle&&other.Source==b.Source&&other.Complete==b.Complete&&other.Attached==b.Attached&&ulong.TryParse(b.Source,out _)&&b.Complete!="?");
            var values=b.Complete.Split(',');Need(values.Length is >0 and <=1024&&values.Length%2==0);var mappings=new List<AblEffectiveFieldPair>();
            for(int i=0;i<values.Length;i+=2){var dest=values[i].Split('.');var src=values[i+1].Split('.');Need(dest.Length==2&&src.Length==2&&dest[0].Equals(b.Name,StringComparison.OrdinalIgnoreCase)&&dest.Concat(src).All(Name));
                var field=b.Fields.SingleOrDefault(f=>f.Name.Equals(dest[1],StringComparison.OrdinalIgnoreCase));Need(field is not null);
                var table=catalog.Objects.Where(o=>o.Kind=="Table"&&o.Name.Equals(src[0],StringComparison.OrdinalIgnoreCase)).ToList();Need(table.Count==1);
                var sourceField=catalog.Objects.Where(o=>o.Kind=="Field"&&o.ParentId==table[0].Id&&o.Name.Equals(src[1],StringComparison.OrdinalIgnoreCase)).ToList();Need(sourceField.Count==1&&sourceField[0].TypeName?.Equals(field!.Type,StringComparison.OrdinalIgnoreCase)==true&&sourceField[0].Extent==field.Extent);
                bool explicitPair=false;if(b.Attached!="?"){var explicitValues=b.Attached.Split(',');Need(explicitValues.Length%2==0);for(int x=0;x<explicitValues.Length;x+=2)if(explicitValues[x].Equals(values[i+1],StringComparison.OrdinalIgnoreCase)&&explicitValues[x+1].Equals(dest[1],StringComparison.OrdinalIgnoreCase))explicitPair=true;}
                mappings.Add(new(b.Name,field!.Name,src[0],src[1],explicitPair?"ExplicitPairlist":"CompleteMapDefault"));}
            pairs.Add(new(b.Name,identity(b.Handle),identity(b.Source),"ObservedEffectiveMapOnly",b.Attached=="?"?"Unknown; default complete map remains usable":"ExplicitPairsCaptured",mappings));}
        AblInstanceStage Stage(Event e){long offset=0;for(int i=0;i<e.Line;i++)offset+=Encoding.UTF8.GetByteCount(physical[i])+1;return new("Schema:"+e.Phase,e.Line+1,offset,Encoding.UTF8.GetByteCount(lines[e.Line]),Sha(Encoding.UTF8.GetBytes(lines[e.Line])));}
        return new(expected.Canonical==actual.Canonical?"CompatibleNativeCompiledSchema":"IncompatibleNativeCompiledSchema",actual.XmlSha256,schemaEntry.Sha256!,[declarationA!,declarationB!],[Stage(definition),Stage(caller),Stage(callee)],pairs,
            ["Scalar fields only; exact native schema including relations/indexes","Not a row read/write or callback proof","Catalogue is profile-pinned; no physical database attribution","Instrumented laboratory, not business acceptance"])
            {DefinitionSchemaSha256=expected.XmlSha256,CalleeSchemaSha256=inside.XmlSha256,Buffers=inside.Buffers.Select(b=>new AblNativeBufferShape(b.Name,b.Fields)).ToList()};
    }
}
