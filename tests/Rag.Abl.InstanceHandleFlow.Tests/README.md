# Procedure-instance handle source context

Core `abl-dynamic-origin/2` adds a typed, conditional `ProcedureCreation` origin
to the existing receiver trace. It is never eligible as a procedure name, a
HANDLE value, or an observed instance. It never upgrades DATASET or dispatch.
Declaration, creation and local call hops retain original byte-range citations.

The closed subset requires one unique, non-shared module HANDLE NO-UNDO,
one inventoried literal PERSISTENT SET in main, and a straight-line chain of
no-argument local RUN calls to a literal RUN IN use. Routine definitions are
not execution. Normal completion is a condition, not a runtime assertion.
No external-entry coverage, lifetime or absence of hidden effects is claimed.
Any receiver dispatch clears held contexts before subsequent uses.

External-only entry, initialization in a separately called routine, multiple
creations, shadow/shared declarations, alias, escape, unknown call, assignment,
event, branch or unsafe include/scope context preserve Unknown. Any unsupported
statement discards all facts in that unit, including earlier ones. Limits:
256 statements/steps, eight hops, 64 facts, plus normal text/token and aggregate
map budgets. Cancellation does not publish a fact. No source execution tool
or additional product view is added.

Legacy v1 drafts omit the optional field, preserving encoding/graph validation.
They remain historical, not current v2 results. Versioned tasks prevent reusing
their map; older binaries do not gain permission to reinterpret v2 results.

## Reproduction

Use the single checkout and fresh output directories. Native proof requires the
already authorized Windows OpenEdge 11.7 executable matching the script's hash.
No database is connected. Only own minimal sources are compiled/executed;
PREPROCESS, XREF and DEBUG-LIST are captured before the product comparison.

```powershell
& tests/Rag.Abl.InstanceHandleFlow.Tests/Invoke-Native.ps1 `
  -InstallationRoot $authorizedOpenEdgeRoot -OutputDirectory $nativeOutput
dotnet build tests/Rag.Abl.InstanceHandleFlow.Tests -c Release `
  -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.InstanceHandleFlow.Tests/Release/net10.0/Rag.IntegrationTests.dll `
  core $freshCoreOutput $nativeOutput $existingSealedV1State
dotnet artifacts/bin/Rag.Abl.InstanceHandleFlow.Tests/Release/net10.0/Rag.IntegrationTests.dll `
  edge $freshCoreOutput
```

Native positive owner bytes equal the indexed positive. Child observations are
not indexed expected answers. Negatives cover error 2125 before initialization,
resetting to another receiver, and distinct owners of the same file. The inner
error does not reliably set the outer RUN's ERROR-STATUS: the script checks the
native error and invocation count. Native owner/child handles are observations
of those executions only, not identity proved by equal rows or physical files.

Core reproduces the old missing origin by removing the new field from otherwise
identical legacy calls/expressions, then checks unchanged dispatch candidates.
Edge uses its own profile, localhost host and synthetic read credentials:
Code -> Lineage -> dynamic calls -> **Rastrear receptor** -> creation citation;
another source, anonymous access and revoked source are denied. No model or
5079 is used. Processes close on completion/failure.

After the existing frozen public ProDataSet ingestion replay (including its
explicit native Windows include-policy receipt), run:

```powershell
dotnet artifacts/bin/Rag.Abl.InstanceHandleFlow.Tests/Release/net10.0/Rag.IntegrationTests.dll `
  public $publicReplayOutput
```

That control requires OrderEntity.p's receiver to remain unknown and writes a
barrier receipt and sealed state. It cannot manufacture successful dispatch,
signature, callback or accumulation. No upstream source is redistributed.
