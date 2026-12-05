using Rag.Core;
using Microsoft.Data.Sqlite;

static class PortableReferencesSuite
{
    static readonly List<object> Checks=[]; static string Output="";
    static void Check(string name,bool pass){Checks.Add(new{name,pass});File.WriteAllText(Path.Combine(Output,"checks.json"),Wire.Encode(Checks));Console.WriteLine((pass?"PASS ":"FAIL ")+name);if(!pass)throw new Exception(name);}
    static bool Reject(Action a){try{a();return false;}catch(Exception e)when(e is IOException or InvalidOperationException or UnauthorizedAccessException or OperationCanceledException){return true;}}
    static PortableReferenceRegistration Cli(string state,string package,string sha,string revision)
    {
        using var output=new StringWriter();using var error=new StringWriter();
        var result=Rag.Cli.Program.Run(["pilot","portable-register","--state",state,"--package",package,"--sha256",sha,"--preview",revision,"--offline-confirmed","true"],output,error);
        if(result!=0)throw new Exception("Registration CLI: "+error+output);
        return Wire.Decode<PortableReferenceRegistration>(output.ToString());
    }
    internal static void Register(string root)
    {
        if(!File.Exists(Path.Combine(root,"synthetic-compaction.fixture")))throw new Exception("Own fixture required");
        Workspace.ReleaseLibraryIndexes();SqliteConnection.ClearAllPools();var state=Path.Combine(root,"state");
        var preview=PortableWorkspaceRecovery.Preview(state,[]);Wire.Require(preview.Ready,Wire.Encode(preview.Blockers));
        var package=Path.Combine(root,"own-portable.zip");var created=PortableWorkspaceRecovery.Create(state,package,[],preview.Revision,true);
        var registered=Cli(state,package,created.PackageSha256,preview.Revision);
        File.WriteAllText(Path.Combine(root,"portable-registration.json"),Wire.Encode(registered));
    }
    internal static async Task Run(string output,bool baseline)
    {
        if(Directory.Exists(output))throw new Exception("Fresh synthetic output required");Directory.CreateDirectory(output);Output=output;
        var root=Path.Combine(output,"donor");var w=await GenerationSuite.Seed(root);var state=Path.Combine(root,"state");Workspace.ReleaseLibraryIndexes();SqliteConnection.ClearAllPools();
        var before=PilotContinuity.Fingerprint(state);var preview=PortableWorkspaceRecovery.Preview(state,[]);Check("explicit-portable-preflight-ready",preview.Ready);
        var package=Path.Combine(output,"own-portable.zip");var created=PortableWorkspaceRecovery.Create(state,package,[],preview.Revision,true);
        Check("ordinary-create-preserves-source-without-silent-registration",Wire.Encode(before)==Wire.Encode(PilotContinuity.Fingerprint(state)));
        var gap=w.ReviewDocumentLibraryGenerationReferences("one");
        Check("controlled-export-has-no-reference-inventory-until-explicit-registration",!gap.RecoveryPoints.Any(p=>p.Kind=="ManagedPortablePackage")&&!gap.HistoryRegistryComplete&&!gap.CanRetire);
        if(baseline){File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{baselineGap=true,passed=Checks.Count}));return;}
        // The baseline review may observe SQLite readonly metadata only; pin a fresh source preview.
        preview=PortableWorkspaceRecovery.Preview(state,[]);
        Check("stale-preview-and-wrong-package-pin-rejected",Reject(()=>PortableWorkspaceRecovery.RegisterReferences(state,package,created.PackageSha256,new string('f',64),true))&&Reject(()=>PortableWorkspaceRecovery.RegisterReferences(state,package,new string('f',64),preview.Revision,true)));
        var registered=Cli(state,package,created.PackageSha256,preview.Revision);var receiptFile=Path.Combine(state,PortableReferenceRegistry.Folder,registered.ReceiptSha256+".json");
        var receipt=Wire.Decode<PortableReferenceReceipt>(File.ReadAllText(receiptFile));
        var after=PilotContinuity.Fingerprint(state);
        Check("registration-only-adds-sealed-metadata-no-state-index-or-content-change",before.All(p=>after.TryGetValue(p.Key,out var sha)&&sha==p.Value)&&after.Keys.Except(before.Keys).All(PortableReferenceRegistry.IsRegistry));
        Check("receipt-pins-exact-evidence-and-source-index-plus-package-members",receipt.References.Single().EvidenceIds.Count>0&&receipt.RequiredFiles.Any(f=>f.Kind=="Index")&&receipt.RequiredFiles.Any(f=>f.Kind=="Original")&&receipt.RequiredFiles.Any(f=>f.Kind=="PackageMember"));
        var repeated=Cli(state,package,created.PackageSha256,PortableWorkspaceRecovery.Preview(state,[]).Revision);
        Check("registration-repeat-is-idempotent",repeated.ReceiptSha256==registered.ReceiptSha256&&Directory.GetFiles(Path.GetDirectoryName(receiptFile)!).Length==1);
        var target=Path.Combine(output,"restored");var restored=PortableWorkspaceRecovery.Restore(package,target,created.PackageSha256,true);
        var first=receipt.References.Single();var restoredCore=new Workspace(Path.Combine(target,"state"));
        Check("isolated-real-restore-opens-same-exact-evidence",first.EvidenceIds.All(e=>restoredCore.ResolveDocumentLibraryCitation("one",e,default,first.Publication).Segment.Text.Contains("ZX45")));
        restoredCore.SetDocumentLibraryAccess("one","record.txt",false);
        Check("restored-reader-revocation-still-denies",Reject(()=>new Workspace(Path.Combine(target,"state")).ResolveDocumentLibraryCitation("one",first.EvidenceIds[0],default,first.Publication)));
        var plan=w.PlanDocumentLibraryGeneration("one");w.ApplyDocumentLibraryGeneration("one",plan.PlanId!,true);
        var view=w.ReviewDocumentLibraryGenerationReferences("one");File.WriteAllText(Path.Combine(output,"inventory.json"),Wire.Encode(view));var point=view.RecoveryPoints.Single(p=>p.Kind=="ManagedPortablePackage");
        Check("administration-maps-export-to-historical-and-duplicated-copies-without-independence",point.PortableReferences.All(r=>r.Match=="ExactProtected")&&point.PhysicalCopies.Count>1&&point.PortableFiles.Count==receipt.RequiredFiles.Count&&!view.CanRetire&&point.Status=="RecordedDependencyProtected");
        Check("metadata-does-not-expose-path-document-text-or-name",!Wire.Encode(view).Contains(Path.GetFullPath(output))&&!Wire.Encode(view).Contains("ZX45")&&!Wire.Encode(view).Contains("record.txt"));
        var fresh=Workspace.OpenReadOnly(state).ReviewDocumentLibraryGenerationReferences("one",view.ReviewId);Check("restart-keeps-registered-dependency",fresh.RecoveryPoints.Any(p=>p.ReceiptSha256==registered.ReceiptSha256));
        w.SetDocumentLibraryAccess("one","record.txt",false);
        Check("old-registration-and-review-rejected-after-ACL-revocation",Reject(()=>PortableWorkspaceRecovery.RegisterReferences(state,package,created.PackageSha256,preview.Revision,true))&&Reject(()=>w.ReviewDocumentLibraryGenerationReferences("one",view.ReviewId)));
        var denied=w.ReviewDocumentLibraryGenerationReferences("one");Check("revoked-reference-remains-protected-never-grants-citation",denied.RecoveryPoints.Any(p=>p.Kind=="ManagedPortablePackage")&&denied.References.All(r=>r.CurrentAccess=="DeniedOrNotCurrent")&&Reject(()=>w.ResolveDocumentLibraryCitation("one",first.EvidenceIds[0],default,first.Publication)));
        var body=File.ReadAllText(receiptFile);File.WriteAllText(receiptFile,"{");
        Check("corrupt-receipt-protects-all-without-stale-classification",!w.ReviewDocumentLibraryGenerationReferences("one").InventoryComplete&&w.ReviewDocumentLibraryGenerationReferences("one").Blockers.Any(b=>b.Contains("Registro portable"))&&Reject(()=>w.ReviewDocumentLibraryGenerationReferences("one",denied.ReviewId)));
        File.WriteAllText(receiptFile,body);File.Move(receiptFile,Path.Combine(output,"held-receipt.json"));var missing=w.ReviewDocumentLibraryGenerationReferences("one");
        Check("missing-receipt-never-means-no-external-dependency",!missing.CanRetire&&!missing.HistoryRegistryComplete&&missing.Blockers.Any(b=>b.Contains("sin registro"))&&!missing.RecoveryPoints.Any(p=>p.Kind=="ManagedPortablePackage"));File.Move(Path.Combine(output,"held-receipt.json"),receiptFile);
        Check("duplicate-dependency-IDs-and-reference-rejected",Reject(()=>PortableReferenceRegistry.Validate(receipt with{RequiredFiles=receipt.RequiredFiles.Append(receipt.RequiredFiles[0]).ToList()}))&&Reject(()=>PortableReferenceRegistry.Validate(receipt with{References=receipt.References.Append(first).ToList()})));
        var incompatible=receipt with { References=[first with { EvidenceIds=[new string('f',64)] }] };var other=PortableReferenceRegistry.Save(state,incompatible);
        var unclassified=w.ReviewDocumentLibraryGenerationReferences("one");Check("validly-shaped-but-unmatched-evidence-protects-all-generations",!unclassified.InventoryComplete&&unclassified.RecoveryPoints.Any(p=>p.ReceiptSha256==other&&p.PortableReferences.All(r=>r.Match=="UnclassifiedProtected")&&p.PhysicalCopies.Count==unclassified.Generations.Count));
        File.WriteAllText(Path.Combine(state,PortableReferenceRegistry.Folder,".pending-own-fixture"),"FICTICIO registro interrumpido");
        Check("interrupted-registration-is-not-accepted-as-complete",!w.ReviewDocumentLibraryGenerationReferences("one").InventoryComplete&&w.ReviewDocumentLibraryGenerationReferences("one").Blockers.Any(b=>b.Contains("Registro portable")));
        var damaged=Path.Combine(output,"damaged.zip");File.WriteAllText(damaged,"FICTICIO corrupto");Check("corrupt-package-does-not-register",Reject(()=>PortableWorkspaceRecovery.RegisterReferences(state,damaged,created.PackageSha256,preview.Revision,true)));
        using(var ct=new CancellationTokenSource()){ct.Cancel();Check("cancelled-registration-does-not-write",Reject(()=>PortableWorkspaceRecovery.RegisterReferences(state,package,created.PackageSha256,preview.Revision,true,ct.Token))&&File.ReadAllText(receiptFile)==body);}
        File.WriteAllText(Path.Combine(output,"result.json"),Wire.Encode(new{passed=Checks.Count,synthetic=true,retirement=false,packageRestored=true,receipt=registered.ReceiptSha256}));Workspace.ReleaseLibraryIndexes();
    }
}
