# Physical include scopes and observed ProDataSet instance controls

`abl-dynamic-origin/3` adds a dependency on the profile include projection to
dynamic extraction. The persisted receiver expression can cite its module HANDLE
declaration across a procedure boundary even when raw include markers made local
binding unsafe. This changes the core graph, not a new product view.

Supported: a unique physical-root `DEFINE VARIABLE name AS HANDLE NO-UNDO`,
ASCII identifier, main or a closed simple PROCEDURE in the same physical root,
11.7 profile, complete bounded projection with no unsupported substitution or
namespace collision. Declaration, routine header and receiver are mapped back
to exact source slices; sources are reverified before completing the binding.
Unclassified/shared/shadow/abbreviated declarations, ambiguous includes, unknown
profile, nonphysical origin or other language preserve unknown. A declaration
in an include itself is not yet a supported receiver declaration in this cut.

This is lexical storage scope, **not** a reaching definition, handle value,
runtime instance, call-order proof or verified DATASET transfer. Existing
CandidatesOnly/Unknown and runtime guards remain. A partial published include
map can feed only the v3 extraction consumer's conservative fallback; an
incomplete root cannot yield bindings, and unrelated task types remain blocked.
Cancelled/failed producers without a published map remain blocked. V1/v2
records keep their original validation/encoding and are not interpreted as v3.

Limits: existing source/aggregate caps; 1 MiB virtual root, 25k tokens, 5k
control nodes, 256 tokens per statement and 64 RUN sites per unit. No automatic
library migration, native execution endpoint or new menu is introduced.

## Reproduce

Use the single checkout, the already authorized local OpenEdge 11.7 installation
and the previously frozen public-source record. Output directories must be new.
The record/reference digest is pinned; no external source code is redistributed.

```powershell
& tests/Rag.Abl.ReceiverScopes.Tests/Invoke-ProDataSet.ps1 `
  -InstallationRoot $authorizedOpenEdgeRoot -RecordRoot $frozenRecord -OutputDirectory $nativeOutput
dotnet build tests/Rag.Abl.ReceiverScopes.Tests -c Release `
  -m:1 /nodeReuse:false /p:UseSharedCompilation=false /p:IncludeBundledOmniIkRuntime=false
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll `
  core $freshCoreOutput $nativeOutput $sealedV2Workspace $frozenRecord
```

The script creates one disposable Sports2000 laboratory database and uses
`-RO -1`, bounded hidden children and the pinned compiler. The executed sources
are **instrumented derivatives**: log probes plus explicit own test hooks for
replacement and skipping initialization. They are not byte-identical to the
original nor native application captures. Original files/reference stay intact;
RAG indexes only the original six sources, not the driver, probes, outputs or
expected aggregates. Native handles are compared during the call, within one
PID/thread/run. Equal rows or file names never establish instance identity.

Seven scenarios: order 1, order 2, absent order, two owners, reassignment,
uninitialized path and caller request BY-REFERENCE against formal BY-VALUE.
The same ordered query result is compared with the previously frozen direct
AVM oracle. No-init's zero-valued counters are **not a proved zero**: native
5705/2125 make that outcome unknown/failed. The trace's `-1` callback locations
are not original source lines. Callback semantics are not accepted by this test.

After the existing ProDataSet ingestion replay with the pinned Windows include
policy receipt, run the following against its fresh output:

```powershell
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll public $publicReplay
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge $publicReplay
```

The first saves scope/trace/sealed-state proof. The second uses an owned Edge
profile, localhost-only temporary host and synthetic read tokens; Code ->
Lineage -> dynamic calls -> Rastrear receptor opens the original declaration.
Other-source/anonymous/stale access and revocation are checked, then host and
browser close. It does not start Ollama or use 5079. Native identity controls
remain local test evidence: they are not yet a new accepted runtime-import
contract or automatic business-rule proof. DATASET contracts and callbacks
remain separate pending product work.

## Runtime admission (subsequent cut)

`instances NEW_OUTPUT NATIVE_CAPTURE FRESH_PUBLIC_REPLAY` now generates the
separate `abl-instance-laboratory/1` host packet, validates and imports the actual
capture and runs adversarial derivatives. `edge FRESH_PUBLIC_REPLAY` detects its
`runtime-packet.json` and exercises the existing runtime panel, original callsite,
two instances, reassignment, no initialization, permissions and revocation.
It never edits static results or reads expected totals as import criteria.

The narrow DATASET reference observation cites actual and formal source; shape
and static contracts remain pending. See [the supported contract](../../docs/F2_INSTANCIAS_RUNTIME.md).
The preceding description of unimported native evidence describes the earlier
scope-only cut, preserved for historical reports. No 5079 or Ollama operations.

Schema/map capture is explicit with `Invoke-ProDataSet.ps1 -SchemaMap` and mode
`instances-schema NEW_OUTPUT NATIVE_CAPTURE FRESH_PUBLIC_REPLAY`. Add `-Callbacks`
and use `instances-callback` for the closed temporary-accumulator subset.
Default invocation is unchanged /1; /2 and /3 cannot be downgraded into it.
See [native schema/map/callback limits](../../docs/F2_DATASET_MAPA_CALLBACK.md).

After the runtime import and before queries, `observed-rules NEW_OUTPUT
NATIVE_CAPTURE FRESH_PUBLIC_REPLAY` exercises the real CLI conditioned-candidate
admission. Build Rag.Cli first. `edge FRESH_PUBLIC_REPLAY` detects its marker and
opens the existing ingestion dossier, candidate and original citation, with
permission/revocation controls. See [the deliberately partial DES-014 contract](../../docs/F2_CANDIDATO_CONDICIONADO.md).

After `observed-rules`, run `observed-hypotheses NEW_OUTPUT NATIVE_CAPTURE
FRESH_PUBLIC_REPLAY` to materialize the source-named relation through the existing
hypothesis/review flow. Its frozen package precedes the business question. `edge`
detects `conditioned-hypothesis.json` and tests the existing panel, relation query,
original citations, abstention and revocation. This is deterministic alias/intent
resolution plus a structured relation, not semantic held-out recall. The own
contradiction fixture explicitly pins a schema as required by discovery; the
earlier missing-schema attempt failed in the harness before that contrast ran.
See [scope and remaining DES-014/EVA-019 gates](../../docs/F2_RELACIONES_PROPUESTAS.md).

`meaning-prepare NEW_ROOT` freezes own source-label hypotheses without a question.
Then author `questions.json` with positive/none/renamed/conflict/duplicate/missing-schema
questions and run `meaning-check ROOT`, followed by `edge ROOT`. This reuses the
owned Web/Edge and credential harness. No native or inference run; aliases must
come from original LABEL bytes, never a hardcoded identifier translation.
See [source meaning and reserved-evaluation separation](../../docs/F2_SIGNIFICADO_DESDE_FUENTE.md).

The preparation also includes `tax-es` and `tax-en` labels. After freezing, add
their direct-object questions to questions.json; their names are evidence, not
forbidden words. `relation-intent NEW_OUTPUT MEANING_REPLAY OBSERVED_REPLAY PACKET`
checks the actual Workspace routes against secondary-rule false positives in both
languages. Run it before `meaning-check`, which intentionally invalidates two own
fixtures. The Edge modules test rejection and recovery in the existing panels.
See [intent boundary and the unchanged 19-ACE criteria](../../docs/F2_FRONTERA_INTENCION_Y_PENDIENTES.md).

Standard Consulta adapter (no inference, ABL or real data):

```powershell
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll query-relation-prepare artifacts/query-relations-new
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll query-relation-check artifacts/query-relations-new
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll query-relation-guards artifacts/query-relations-new
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/query-relations-new/positive
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/query-relations-new/conflict
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge artifacts/query-relations-new/none
node --test tests/Rag.Abl.ReceiverScopes.Tests/query-relations-view.test.cjs
```

Preparation freezes candidates before the query protocol. Each Edge run uses the
real standard `ask.html`, an ephemeral loopback host, own browser profile and
short-lived service grants, revoked in `finally`. The positive Edge run retires
its synthetic source, so run Core controls first. The guards change the separate
tax-es source profile. No calls to Ollama, production or an external source.
See [the supported subset and history authorization](../../docs/F2_RELACIONES_EN_CONSULTA.md).

After a fresh public discovery replay and the existing `observed-rules` /
`observed-hypotheses` imports, run `runtime-query-prepare CUT NATIVE_CAPTURE`.
`CUT/replay` is that replay. It creates isolated host catalogs sharing the same
read-only analysis; no library or source-tree clone. Then run:

```powershell
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll runtime-query-check CUT NATIVE_CAPTURE
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll runtime-query-guards CUT NATIVE_CAPTURE
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge CUT/normal
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge CUT/absent
dotnet artifacts/bin/Rag.Abl.ReceiverScopes.Tests/Release/net10.0/Rag.IntegrationTests.dll edge CUT/ambiguous
```

`edge CUT/red` omits the query runtime opt-in, for a baseline before the adapter.
Native captures and oracle remain unchanged. Runtime Edge waits at most 90 s per
UI condition (other modes retain 24 s), records actual latency, and closes each
host/browser before the next. Positive runs retire only their own source catalog.
Guards use a separate catalog and metadata-only negative packets; no native data
is changed or run. No generator or 5079. See [the runtime contract](../../docs/F2_RUNTIME_EN_PREGUNTAR.md).
