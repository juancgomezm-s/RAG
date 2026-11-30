using System.Text.Json;
using Rag.RemoteData.Admin;
using Rag.RemoteData.Contracts;

var checks = 0;
var failures = new List<string>();
void Check(string name, bool condition) { checks++; if (!condition) failures.Add(name); }
async Task<bool> Reject(Func<Task> action)
{
    try { await action(); return false; }
    catch (ArgumentException) { return true; }
}

async Task<bool> RejectConflict(Func<Task> action)
{
    try { await action(); return false; }
    catch (RemoteProfileConflictException) { return true; }
}

async Task<bool> RejectMissing(Func<Task> action)
{
    try { await action(); return false; }
    catch (KeyNotFoundException) { return true; }
}

var root = Path.Combine(Path.GetTempPath(), "rag-remote-admin-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    var store = new RemoteDatabaseProfileStore(root);
    var schemaOnly = new RemoteProfileDraftInput("ventas", "Ventas local", null, null, null, null, null,
        new(true, 20, 4096, 15, 1), new(false, null, null, null, null));
    var savedSchema = await store.CreateAsync(schemaOnly, CancellationToken.None);
    var report = RemoteDatabasePreflight.Evaluate(savedSchema, RemoteDatabasePreflightContext.Unconfigured);
    var schemaResult = report.Operations.Single(item => item.Operation == RemoteOperation.SchemaRead);
    var dataResult = report.Operations.Single(item => item.Operation == RemoteOperation.DataRead);
    Check("preflight is explicit that no remote connection was attempted", !report.RemoteConnectionAttempted && report.Notice.Contains("No se abrió una conexión", StringComparison.Ordinal));
    Check("schema preflight runs independently and reports blockers", schemaResult.Status == "blocked" && schemaResult.Checks.Any(item => item.Code == "query-catalog" && !item.Passed));
    Check("preflight reports the missing secure credential binding without asking for a secret", schemaResult.Checks.Any(item => item.Code == "credential-binding" && item.Message.Contains("referencia opaca", StringComparison.OrdinalIgnoreCase)));
    Check("data permission stays disabled independently", dataResult.Status == "disabled" && dataResult.Checks.Count == 0);
    Check("schema and data operation activation are stored separately", savedSchema.SchemaReadEnabled && !savedSchema.DataReadEnabled);
    Check("creation and preflight report the same initial revision", savedSchema.Revision == 1 && report.ProfileRevision == 1);

    var dataOnly = schemaOnly with
    {
        Id = "ventas-data",
        SchemaRead = new(false, null, null, null, null),
        DataRead = new(true, 50, 8192, 30, 2),
        DataCatalogId = "sales.reads.v1"
    };
    var savedData = await store.CreateAsync(dataOnly with { ExpectedRevision = 0 }, CancellationToken.None);
    var dataReport = RemoteDatabasePreflight.Evaluate(savedData, RemoteDatabasePreflightContext.Unconfigured);
    Check("data preflight runs independently", dataReport.Operations.Single(item => item.Operation == RemoteOperation.DataRead).Status == "blocked");
    Check("disabled schema remains disabled while data is configured", dataReport.Operations.Single(item => item.Operation == RemoteOperation.SchemaRead).Status == "disabled");
    Check("operation-specific row and byte limits are retained", savedData.DataReadLimits is { MaxRows: 50, MaxBytes: 8192, TimeoutSeconds: 30, MaxConcurrency: 2 });
    Check("catalog references are IDs, not query text", savedData.DataCatalogId == "sales.reads.v1");

    var json = await File.ReadAllTextAsync(Path.Combine(root, "remote-database-profiles.json"));
    Check("persisted profile has no password or connection-string field", !json.Contains("\"password\"", StringComparison.OrdinalIgnoreCase)
        && !json.Contains("connectionString", StringComparison.OrdinalIgnoreCase));
    Check("profile list and lookup are bounded local reads", (await store.ListAsync(CancellationToken.None)).Count == 2
        && (await store.FindAsync("ventas", CancellationToken.None))?.Id == "ventas");
    Check("safe profile view exposes only the presence bit, never the credential reference", typeof(RemoteDatabaseProfileDraft).GetProperties().All(property =>
        property.PropertyType != typeof(SecretReference) && property.Name is not "CredentialReference" and not "Password" and not "ConnectionString"));

    const string opaqueReference = "secret-ref:fixture-credential-id";
    var withReference = schemaOnly with { Id = "ventas-ref", CredentialReferenceMode = CredentialReferenceMode.Replace, CredentialReference = new(opaqueReference) };
    var savedReference = await store.CreateAsync(withReference, CancellationToken.None);
    Check("opaque reference is stored without exposing it in the returned profile", savedReference.HasCredentialReference
        && !JsonSerializer.Serialize(savedReference).Contains(opaqueReference, StringComparison.Ordinal));
    var referenceReport = RemoteDatabasePreflight.Evaluate(savedReference, RemoteDatabasePreflightContext.Unconfigured);
    Check("local preflight knows a reference exists but does not claim its secure store is integrated", referenceReport.Operations.Single(item => item.Operation == RemoteOperation.SchemaRead).Checks
        .Any(item => item.Code == "credential-binding" && item.Message.Contains("almacén seguro", StringComparison.OrdinalIgnoreCase)));
    var persistedWithReference = await File.ReadAllTextAsync(Path.Combine(root, "remote-database-profiles.json"));
    Check("profile persistence stores only the opaque credential reference, not a password", persistedWithReference.Contains(opaqueReference, StringComparison.Ordinal)
        && !persistedWithReference.Contains("password=", StringComparison.OrdinalIgnoreCase));
    var keepReference = withReference with { Name = "Ventas editada", CredentialReferenceMode = CredentialReferenceMode.Keep, CredentialReference = null,
        ExpectedRevision = savedReference.Revision };
    var keptReference = await store.UpdateAsync(withReference.Id, keepReference, CancellationToken.None);
    Check("editing a profile keeps an existing opaque reference when the field stays blank", keptReference.HasCredentialReference);
    var clearedReference = await store.UpdateAsync(withReference.Id, keepReference with { Name = "Ventas sin referencia",
        CredentialReferenceMode = CredentialReferenceMode.Clear, ExpectedRevision = keptReference.Revision }, CancellationToken.None);
    Check("removing a reference is an explicit separate profile action", !clearedReference.HasCredentialReference);
    Check("clear removes only the opaque pointer from local profile state", !(await File.ReadAllTextAsync(Path.Combine(root, "remote-database-profiles.json"))).Contains(opaqueReference, StringComparison.Ordinal));

    var canary = "CANARY-PASSWORD-DO-NOT-ECHO-4811";
    var secretInput = schemaOnly with { Host = "postgres://user:" + canary + "@db.example.invalid/knowledge" };
    string? rejectionMessage = null;
    try { await store.CreateAsync(secretInput, CancellationToken.None); }
    catch (ArgumentException ex) { rejectionMessage = ex.Message; }
    Check("URI or pasted credential rejected", rejectionMessage is not null);
    Check("rejection does not repeat supplied credential text", rejectionMessage?.Contains(canary, StringComparison.Ordinal) != true);
    Check("rejected credential input was not persisted", !(await File.ReadAllTextAsync(Path.Combine(root, "remote-database-profiles.json"))).Contains(canary, StringComparison.Ordinal));
    string? referenceRejection = null;
    try { await store.CreateAsync(schemaOnly with { Id = "ventas-bad-ref", CredentialReferenceMode = CredentialReferenceMode.Replace, CredentialReference = new(canary) }, CancellationToken.None); }
    catch (ArgumentException ex) { referenceRejection = ex.Message; }
    Check("password-like text rejected from credential-reference field", referenceRejection is not null);
    Check("credential-reference rejection does not echo user input", referenceRejection?.Contains(canary, StringComparison.Ordinal) != true);
    const string guidReference = "secret-ref:4ebc56c7-63f2-4e1d-9b30-8b35d1b638e4";
    var savedGuidReference = await store.CreateAsync(schemaOnly with
    {
        Id = "ventas-guid-ref", CredentialReferenceMode = CredentialReferenceMode.Replace,
        CredentialReference = new(guidReference)
    }, CancellationToken.None);
    Check("standard UUID-like opaque references remain usable", savedGuidReference.HasCredentialReference
        && !JsonSerializer.Serialize(savedGuidReference).Contains(guidReference, StringComparison.Ordinal));

    var invalidLimits = schemaOnly with { SchemaRead = new(true, 20, null, 15, 1) };
    Check("partial enabled limits rejected", await Reject(() => store.CreateAsync(invalidLimits, CancellationToken.None)));
    var outOfBoundsLimits = schemaOnly with { SchemaRead = new(true, 100001, 4096, 15, 1) };
    Check("out-of-range row limit rejected", await Reject(() => store.CreateAsync(outOfBoundsLimits, CancellationToken.None)));

    const string rejectedReference = "secret-ref:fixture-misplaced-value";
    var invalidName = schemaOnly with { Id = "invalid-name", Name = "\t " + rejectedReference + " " };
    var invalidCatalog = schemaOnly with { Id = "invalid-catalog", SchemaCatalogId = " SECRET-REF:fixture-misplaced-value " };
    var storePath = Path.Combine(root, "remote-database-profiles.json");
    var beforeRejections = await File.ReadAllTextAsync(storePath);
    string? rejectedNameMessage = null;
    try { await store.CreateAsync(invalidName, CancellationToken.None); }
    catch (ArgumentException ex) { rejectedNameMessage = ex.Message; }
    Check("normalized credential prefix rejected outside the dedicated field without echoing", rejectedNameMessage is not null
        && !rejectedNameMessage.Contains(rejectedReference, StringComparison.OrdinalIgnoreCase)
        && await Reject(() => store.CreateAsync(invalidCatalog, CancellationToken.None)));
    Check("rejected normalized reference leaves catalog readable and bytes identical",
        await File.ReadAllTextAsync(storePath) == beforeRejections
        && (await store.ListAsync(CancellationToken.None)).All(profile => !profile.Name.Contains(rejectedReference, StringComparison.OrdinalIgnoreCase)));

    Check("duplicate create cannot overwrite a profile or inherit its reference", await RejectConflict(() =>
        store.CreateAsync(schemaOnly with { Id = savedGuidReference.Id, Name = "Otro borrador", ExpectedRevision = 0 }, CancellationToken.None)));
    Check("edit cannot change identity to an existing ID", await Reject(() =>
        store.UpdateAsync(savedSchema.Id, dataOnly with { ExpectedRevision = savedSchema.Revision }, CancellationToken.None)));
    Check("edit cannot create a missing ID", await RejectMissing(() =>
        store.UpdateAsync("sin-perfil", schemaOnly with { Id = "sin-perfil", ExpectedRevision = 1 }, CancellationToken.None)));
    Check("edit requires a positive revision", await Reject(() =>
        store.UpdateAsync(savedSchema.Id, schemaOnly with { ExpectedRevision = 0 }, CancellationToken.None)));
    Check("rejected identity operations preserve all profiles byte for byte", await File.ReadAllTextAsync(storePath) == beforeRejections);

    var disabledData = await store.UpdateAsync(savedData.Id, dataOnly with
    {
        ExpectedRevision = savedData.Revision,
        DataRead = new(false, null, null, null, null)
    }, CancellationToken.None);
    Check("disabling a read retains its catalog and limits and advances the revision",
        !disabledData.DataReadEnabled && disabledData.DataReadLimits == savedData.DataReadLimits
        && disabledData.DataCatalogId == savedData.DataCatalogId && disabledData.Revision == savedData.Revision + 1);
    var disabledReport = RemoteDatabasePreflight.Evaluate(disabledData, RemoteDatabasePreflightContext.Unconfigured);
    Check("stored disabled limits do not enable preflight", disabledReport.ProfileRevision == disabledData.Revision
        && disabledReport.Operations.Single(item => item.Operation == RemoteOperation.DataRead).Status == "disabled");
    var beforeStale = await File.ReadAllTextAsync(storePath);
    Check("stale editor cannot re-enable data or alter persisted bytes", await RejectConflict(() =>
        store.UpdateAsync(savedData.Id, dataOnly with { ExpectedRevision = savedData.Revision }, CancellationToken.None))
        && await File.ReadAllTextAsync(storePath) == beforeStale);
    var reopened = new RemoteDatabaseProfileStore(root);
    var reloaded = await reopened.FindAsync(disabledData.Id, CancellationToken.None);
    Check("disabled limits and revision remain after reopening the store", reloaded is not null && reloaded.Revision == disabledData.Revision
        && reloaded.DataReadLimits == savedData.DataReadLimits && !reloaded.DataReadEnabled);
    var limits = disabledData.DataReadLimits!;
    var reenabledData = await reopened.UpdateAsync(disabledData.Id, dataOnly with
    {
        ExpectedRevision = disabledData.Revision,
        DataRead = new(true, limits.MaxRows, limits.MaxBytes, limits.TimeoutSeconds, limits.MaxConcurrency)
    }, CancellationToken.None);
    Check("explicit re-enable preserves configured limits", reenabledData.DataReadEnabled && reenabledData.DataReadLimits == limits);
    var savedDisabledLimits = await reopened.UpdateAsync(reenabledData.Id, dataOnly with
    {
        ExpectedRevision = reenabledData.Revision,
        DataRead = new(false, 10, 4096, 20, 1)
    }, CancellationToken.None);
    Check("complete disabled limits can be persisted without enabling the operation", !savedDisabledLimits.DataReadEnabled
        && savedDisabledLimits.DataReadLimits is { MaxRows: 10, MaxBytes: 4096, TimeoutSeconds: 20, MaxConcurrency: 1 });

    var simultaneous = new[] { "Edición A", "Edición B" }.Select(name => RejectConflict(() =>
        store.UpdateAsync(savedSchema.Id, schemaOnly with { Name = name, ExpectedRevision = savedSchema.Revision }, CancellationToken.None)));
    var conflicts = await Task.WhenAll(simultaneous);
    Check("only one simultaneous update based on the same revision succeeds", conflicts.Count(rejected => rejected) == 1
        && (await store.FindAsync(savedSchema.Id, CancellationToken.None))?.Revision == savedSchema.Revision + 1);

    var legacyRoot = Path.Combine(root, "legacy");
    Directory.CreateDirectory(legacyRoot);
    await File.WriteAllTextAsync(Path.Combine(legacyRoot, "remote-database-profiles.json"),
        """{"formatVersion":1,"profiles":[{"id":"legacy","name":"Anterior","updatedUtc":"2026-11-11T00:00:00Z"}]}""");
    var legacyStore = new RemoteDatabaseProfileStore(legacyRoot);
    var oldProfile = await legacyStore.FindAsync("legacy", CancellationToken.None);
    Check("stored profiles without a revision open as revision one", oldProfile?.Revision == 1);
    var updatedLegacy = await legacyStore.UpdateAsync("legacy", schemaOnly with { Id = "legacy", ExpectedRevision = 1 }, CancellationToken.None);
    Check("legacy profile receives a new persisted revision when edited", updatedLegacy.Revision == 2
        && (await legacyStore.FindAsync("legacy", CancellationToken.None))?.Revision == 2);

    var cancelledRoot = Path.Combine(root, "cancelled");
    var cancelledStore = new RemoteDatabaseProfileStore(cancelledRoot);
    using (var cancelled = new CancellationTokenSource())
    {
        cancelled.Cancel();
        try { await cancelledStore.CreateAsync(schemaOnly, cancelled.Token); failures.Add("cancelled save did not cancel"); }
        catch (OperationCanceledException) { checks++; }
    }
    Check("cancelled save leaves no profile file", !File.Exists(Path.Combine(cancelledRoot, "remote-database-profiles.json")));

    var context = new RemoteDatabasePreflightContext(
        new HashSet<string>(StringComparer.Ordinal) { "example-provider" },
        new HashSet<string>(StringComparer.Ordinal) { "db.example.invalid:5432/knowledge" },
        true,
        new HashSet<string>(StringComparer.Ordinal) { RemoteDatabasePreflight.CatalogKey("example-provider", RemoteOperation.SchemaRead, "schema-catalog.v1") });
    var configured = savedSchema with
    {
        ProviderId = "example-provider", Host = "db.example.invalid", Port = 5432, Database = "knowledge", TlsServerName = "db.example.invalid",
        SchemaCatalogId = "schema-catalog.v1", HasCredentialReference = true
    };
    var configuredReport = RemoteDatabasePreflight.Evaluate(configured, context);
    Check("complete local configuration is only ready for later provider validation", configuredReport.Operations.Single(item => item.Operation == RemoteOperation.SchemaRead).Status == "ready-for-provider-validation"
        && !configuredReport.RemoteConnectionAttempted);
}
finally
{
    if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
}

var result = new
{
    suite = "remote-database-profile-admin",
    status = failures.Count == 0 ? "passed" : "failed",
    scenarios = new[] { "profile-persistence", "operation-separation", "local-preflight", "secret-rejection", "opaque-reference-uuid", "bounded-limits",
        "immutable-identity", "optimistic-concurrency", "disabled-limit-retention", "legacy-revisions", "cancellation" },
    checks,
    failures,
    note = "All inputs and policy values are local fixtures; no remote database connection was attempted."
};
var output = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "artifacts", "database-remotes", "f4-product-candidate-20261111", "admin-tests.json"));
Directory.CreateDirectory(Path.GetDirectoryName(output)!);
await File.WriteAllTextAsync(output, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
Console.WriteLine($"{result.status}: {checks} checks, {failures.Count} failures; no remote connection was attempted.");
foreach (var failure in failures) Console.Error.WriteLine(failure);
return failures.Count == 0 ? 0 : 1;
