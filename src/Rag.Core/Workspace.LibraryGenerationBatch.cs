namespace Rag.Core;

public sealed record LibraryGenerationBatchFamily(string Generation, string Format, string? BindingSha256,
    List<LibraryGenerationArtifact> Files, List<string> Protections)
{
    public bool Eligible => false;
    public string ExclusionProof => "NotAccredited";
}
public sealed record LibraryGenerationBatchIntentStatus(string Operation,string ReceiptSha256,long PreparedRevision,string State);
public sealed record LibraryGenerationBatchPlan(string Library, long StateRevision, string Id, string LibraryGuard,
    string SnapshotSha256, string PreparedByCoreSha256, bool CanPrepareCompatibilityIntent,
    List<LibraryGenerationBatchFamily> Families, List<LibraryManagedReference> References,
    List<LibraryManagedDependency> Dependencies, List<LibraryManagedRecovery> RecoveryPoints, List<string> Blockers)
{
    public LibraryGenerationBatchIntentStatus? Intent { get; init; }
    public string Version => "library-generation-batch-plan/1";
    [System.Text.Json.Serialization.JsonRequired]
    public string RequiredClientProtocol { get; init; } = Workspace.GenerationBatchProtocol;
    public bool ParticipantCoverageVerified => false;
    public bool CanRetire => false;
    public List<string> EligibleGenerations => [];
    public long MovedBytes => 0;
}
public sealed record LibraryGenerationBatchIntent(string Version, string Operation, string State, long PreparedRevision,
    LibraryGenerationBatchPlan Plan, string ReceiptSha256)
{ public bool MovementSupported => false; }
public sealed record LibraryGenerationBatchVerification(string Operation,string ReceiptSha256,long StateRevision,bool SnapshotUnchanged)
{
    public bool ConfirmationAllowed => false;
    public string State => "PreparedBlockedNoMoves";
    public string RequiredClientProtocol => Workspace.GenerationBatchProtocol;
}

public sealed partial class Workspace
{
    public const string GenerationBatchProtocol = "generation-native-and-file-tenure/1";
    private static string BatchLibraryGuard(DocumentLibraryState l) => Wire.Hash(Wire.Encode(l with { RetirementBatch = null }));
    private static string BatchPlanId(LibraryGenerationBatchPlan plan) => Wire.Hash(Wire.Encode(plan with { Id = "" }));
    private static string BatchIntentSeal(LibraryGenerationBatchIntent intent) => Wire.Hash(Wire.Encode(intent with { ReceiptSha256 = "" }));
    internal static void ValidateLibraryGenerationBatch(DocumentLibraryState l)
    {
        if (l.RetirementBatch is not { } i) return;
        Wire.Require(i.Version == "library-generation-batch-intent/1" && i.State == "PreparedBlockedNoMoves"
            && Guid.TryParseExact(i.Operation,"N",out _) && i.Plan is not null && i.Plan.Library == l.Id
            && i.PreparedRevision == i.Plan.StateRevision + 1 && LibraryDigest(i.ReceiptSha256) && i.ReceiptSha256 == BatchIntentSeal(i), "Intención de lote no cubierta o corrupta; no se omite.");
        var p = i.Plan;
        Wire.Require(p.StateRevision >= 0 && LibraryDigest(p.Id) && p.Id == BatchPlanId(p) && LibraryDigest(p.LibraryGuard)
            && LibraryDigest(p.SnapshotSha256) && LibraryDigest(p.PreparedByCoreSha256) && p.CanPrepareCompatibilityIntent
            && p.RequiredClientProtocol==GenerationBatchProtocol && p.Intent is null && p.Families is { Count: > 0 and <= 16 } && p.Families.All(f=>f is not null) && p.Families.Select(f=>f.Generation).Distinct(StringComparer.Ordinal).Count()==p.Families.Count
            && p.Families.All(f => f is not null && (f.Generation == "original" || Guid.TryParseExact(f.Generation,"N",out _))
                && (f.BindingSha256 is null ? f.Format=="Uncovered" : LibraryDigest(f.BindingSha256)&&f.Format==LibraryAdmittedGenerationStorage) && f.Files is { Count: > 0 and <= 64 } && f.Protections is { Count: > 0 and <= 16 })
            && p.References is { Count: <= 256 } && p.Dependencies is { Count: <= 512 } && p.RecoveryPoints is { Count: <= 128 }
            && System.Text.Encoding.UTF8.GetByteCount(Wire.Encode(i)) <= 1024*1024, "Plan de lote inválido o fuera de presupuesto.");
    }

    private LibraryGenerationBatchPlan BuildGenerationBatch(string id, CancellationToken ct)
    {
        var review = ReviewDocumentLibraryGenerationReferences(id,ct:ct);
        return _store.Read(state =>
        {
            Wire.Require(state.Revision == review.StateRevision,"Estado cambió; revisa el lote otra vez.");
            var l = RequireLibrary(state,id); var receipts=(l.IndexGenerationJournal??[]).Concat(l.IndexCompaction is {} last?[last]:[]).ToList();
            var families = review.Generations.GroupBy(a=>a.Generation??"original",StringComparer.Ordinal).OrderBy(g=>g.Key,StringComparer.Ordinal).Select(group => {
                var files=group.OrderBy(a=>a.Id,StringComparer.Ordinal).ToList();var protections=new List<string>{"ParticipantCoverageUnverified"};
                if(group.Key==(l.IndexGeneration??"original"))protections.Add("ActiveGeneration");
                if(l.IndexCompaction is {State:"Promoted"} r && (group.Key==(r.PreviousGeneration??"original") || files.Any(f=>f.Kind=="Backup"&&f.Generation==r.Generation)))protections.Add("LastRollbackAndBackup");
                if(files.Any(f=>f.Classification=="Unclassified"||f.Sha256 is null||!f.Exists))protections.Add("UnclassifiedOrUnavailable");
                if(review.References.Any(r=>r.PhysicalCopies.Intersect(files.Select(f=>f.Id),StringComparer.Ordinal).Any()))protections.Add("HistoricalOrCurrentEvidence");
                if(review.RecoveryPoints.Any(r=>r.PhysicalCopies.Intersect(files.Select(f=>f.Id),StringComparer.Ordinal).Any()))protections.Add("RecoveryDependency");
                string? seal=null;
                foreach(var entry in receipts){if(entry.Generation==group.Key)seal=entry.AdmissionSha256;if(entry.PreviousGeneration==group.Key)seal??=entry.PreviousAdmissionSha256;}
                if(seal is null)protections.Add("FormatOutsideClosedScope");
                return new LibraryGenerationBatchFamily(group.Key,seal is null?"Uncovered":LibraryAdmittedGenerationStorage,seal,files,protections);
            }).ToList();
            var snapshot = Wire.Hash(Wire.Encode(new{review.Generations,review.References,review.ManagedDependencies,review.RecoveryPoints,review.InventoryComplete}));
            var ready = GenerationBlockers(l).Count==0 && l.RetirementBatch is null && l.Storage==LibraryAdmittedGenerationStorage
                && review.InventoryComplete && families.Count is >0 and <=16 && review.ManagedDependencies.Count<=512 && review.RecoveryPoints.Count<=128
                && LibraryGenerationAdmission.SupportsRoot(_store.DirectoryPath);
            var blockers = new List<string>{"No hay acreditación exhaustiva de participantes. La lista de procesos, una versión declarada o esta intención no prueba exclusión externa.",
                "Activa, última reversión/respaldo, evidencia histórica o no clasificada y clientes no amparados permanecen protegidos. No hay generaciones elegibles ni movimiento.",
                "La intención exige el protocolo explícito de admisión nativa y de archivos. Clientes anteriores deben rechazar el estado; no constituye permiso de retiro."};
            if(!ready)blockers.Add("No se puede preparar esta intención: formato, revisión, trabajo o inventario no acreditados en el subconjunto.");
            var plan=new LibraryGenerationBatchPlan(id,state.Revision,"",BatchLibraryGuard(l),snapshot,LibraryIndexStore.GenerationFileSha(typeof(Workspace).Assembly.Location),ready,families,review.References,review.ManagedDependencies,review.RecoveryPoints,blockers);
            if(l.RetirementBatch is {} intent)plan=plan with{Intent=new(intent.Operation,intent.ReceiptSha256,intent.PreparedRevision,intent.State)};
            if(System.Text.Encoding.UTF8.GetByteCount(Wire.Encode(plan))>1024*1024-4096)plan=plan with{CanPrepareCompatibilityIntent=false,Blockers=plan.Blockers.Append("Plan fuera del presupuesto durable de 1 MiB; conservar sin preparar.").ToList()};
            return plan with{Id=BatchPlanId(plan)};
        });
    }
    public LibraryGenerationBatchPlan PlanDocumentLibraryRetirementBatch(string id,CancellationToken ct=default)
    {
        Wire.Require(ValidLibraryId(id),"Biblioteca inválida.");
        using var sync=OpenLibraryLock("sync",sharedRead:true,cancellation:ct);using var access=OpenLibraryLock("access",sharedRead:true,cancellation:ct);
        return BuildGenerationBatch(id,ct);
    }
    public LibraryGenerationBatchIntent PrepareDocumentLibraryRetirementBatch(string id,string planId,bool confirmNoMoves,bool offlineConfirmed,CancellationToken ct=default)
    {
        Wire.Require(confirmNoMoves&&offlineConfirmed&&LibraryDigest(planId),"Confirma ventana offline e intención sin movimientos con cambio de compatibilidad.");
        using var sync=OpenLibraryLock("sync",sharedRead:true,cancellation:ct);using var access=OpenLibraryLock("access",sharedRead:true,cancellation:ct);
        var plan=BuildGenerationBatch(id,ct);Wire.Require(plan.Id==planId&&plan.CanPrepareCompatibilityIntent,"Plan obsoleto o bloqueado.");
        ct.ThrowIfCancellationRequested();
        return _store.Update(state=>{
            ct.ThrowIfCancellationRequested();var l=RequireLibrary(state,id);Wire.Require(state.Revision==plan.StateRevision&&l.RetirementBatch is null&&BatchLibraryGuard(l)==plan.LibraryGuard,"Intención existente o estado desplazado.");
            var intent=new LibraryGenerationBatchIntent("library-generation-batch-intent/1",Guid.NewGuid().ToString("N"),"PreparedBlockedNoMoves",checked(state.Revision+1),plan,"");
            intent=intent with{ReceiptSha256=BatchIntentSeal(intent)};ValidateLibraryGenerationBatch(l with{RetirementBatch=intent});
            state.DocumentLibraries![id]=l with{RetirementBatch=intent};return intent;
        });
    }
    public LibraryGenerationBatchVerification VerifyDocumentLibraryRetirementBatch(string id,string operation,string receiptSha256,CancellationToken ct=default)
    {
        using var sync=OpenLibraryLock("sync",sharedRead:true,cancellation:ct);using var access=OpenLibraryLock("access",sharedRead:true,cancellation:ct);
        var current=BuildGenerationBatch(id,ct);
        return _store.Read(state=>{
            var l=RequireLibrary(state,id);var i=l.RetirementBatch??throw new InvalidOperationException("No hay intención durable.");
            Wire.Require(i.Operation==operation&&i.ReceiptSha256==receiptSha256&&state.Revision==i.PreparedRevision
                && current.StateRevision==state.Revision&&current.SnapshotSha256==i.Plan.SnapshotSha256&&BatchLibraryGuard(l)==i.Plan.LibraryGuard,"Confirmación obsoleta, evidencia o permisos cambiados; no se confirma retiro.");
            return new LibraryGenerationBatchVerification(i.Operation,i.ReceiptSha256,state.Revision,true);
        });
    }
    public void RollbackDocumentLibraryRetirementBatch(string id,string operation,string receiptSha256,bool confirmNoMoves,CancellationToken ct=default)
    {
        Wire.Require(confirmNoMoves,"Confirma retirar sólo la intención; no se restablecen permisos anteriores.");ct.ThrowIfCancellationRequested();
        _store.Update(state=>{
            ct.ThrowIfCancellationRequested();var l=RequireLibrary(state,id);var i=l.RetirementBatch??throw new InvalidOperationException("No hay intención durable.");
            Wire.Require(i.Operation==operation&&i.ReceiptSha256==receiptSha256&&i.State=="PreparedBlockedNoMoves","Recibo incompatible; se conserva el estado.");
            state.DocumentLibraries![id]=l with{RetirementBatch=null};return true;
        });
    }
}
