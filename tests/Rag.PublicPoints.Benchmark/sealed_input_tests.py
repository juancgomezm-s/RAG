"""Reject changed inputs/reference before any provider call. Only public fixture copies."""
import json
import shutil
import subprocess
import sys
from pathlib import Path

frozen, output = map(lambda p: Path(p).resolve(), sys.argv[1:3])
output.mkdir(exist_ok=False)
dll = Path("artifacts/bin/Rag.PublicPoints.Benchmark/Release/net10.0/Rag.IntegrationTests.dll").resolve()
checks = []
for filename in ("input.json", "schema.df", "last-order.p", "source-0.txt", "expected.json"):
    root = output / filename.replace(".", "-")
    source, evidence = root / "fixture", root / "evidence"
    shutil.copytree(frozen, source)
    # A single byte difference must not be installed or read as a different cut.
    with (source / filename).open("ab") as stream:
        stream.write(b" ")
    result = subprocess.run(["dotnet", str(dll), "verify", str(source), str(evidence)],
                            capture_output=True, timeout=30)
    reason = result.stderr.decode("utf-8", errors="replace")
    checks.append(dict(file=filename, rejected=result.returncode != 0,
                       expectedReason=("Frozen reference changed" if filename == "expected.json"
                                       else "Pinned source changed" if filename.startswith("source-")
                                       else "Sealed input changed") in reason,
                       providerCalls=len(list((evidence / "transport").glob("*.body")))))
(output / "checks.json").write_text(json.dumps(checks, indent=2)+"\n", encoding="utf-8")
if not all(c["rejected"] and c["expectedReason"] and c["providerCalls"] == 0 for c in checks):
    raise SystemExit("FAILED: sealed-input rejection")
print("PASS: five changed inputs/reference rejected before provider calls")
