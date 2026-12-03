"""Own PDFs and bounded model-free worker regression; no installs, models or external services."""
import argparse, hashlib, importlib.util, json, logging, subprocess, sys
from pathlib import Path
from types import SimpleNamespace
from unittest import mock

parser = argparse.ArgumentParser()
parser.add_argument("output")
parser.add_argument("--authorized-trial-copy", type=Path)
args = parser.parse_args()
out = Path(args.output).resolve()
out.mkdir(parents=True, exist_ok=False)
repo = Path(__file__).resolve().parents[2]
spec = importlib.util.spec_from_file_location("rag_figure_worker", repo / "workers/docling_pdf/figures.py")
worker = importlib.util.module_from_spec(spec)
spec.loader.exec_module(worker)
logging.disable(logging.CRITICAL)
subprocess.run([sys.executable, "-B", str(Path(__file__).with_name("make-fixtures.py")), str(out / "fixtures")], check=True)
source = out / "fixtures/bitmap-mask.pdf"
checks = []

def check(name, passed):
    checks.append(dict(name=name, passed=bool(passed)))
    (out / "checks.json").write_text(json.dumps(checks, indent=2), encoding="utf-8")
    if not passed:
        raise AssertionError(name)
    print("PASS " + name, flush=True)

def rejects(name, action, message):
    try:
        action()
    except ValueError as error:
        check(name, str(error) == message)
    else:
        check(name, False)

report = worker.extract(str(source))
check("native-mask-does-not-discard-verified-bitmap", len(report["figures"]) == 1 and len(report["omissions"]) == 1)
check("native-mask-provenance-and-reason", report["omissions"][0]["page"] == 1 and report["omissions"][0]["reason"] == "bitmap-unavailable")
check("source-identity-preserved", report["sourceSha256"] == hashlib.sha256(source.read_bytes()).hexdigest())
(out / "synthetic-report.json").write_bytes(worker.serialize_report(report))
result = subprocess.run([sys.executable, "-I", "-B", str(repo / "workers/docling_pdf/figures.py"), str(source)], capture_output=True, check=True)
check("cli-matches-module", json.loads(result.stdout) == report)

from docling.datamodel.base_models import ConversionStatus
from docling_core.types.doc import BoundingBox, CoordOrigin, DoclingDocument, ImageRef, ProvenanceItem, Size, PictureItem
from PIL import Image

def document(count=1, bitmap=True, size=(128, 128)):
    doc = DoclingDocument(name="synthetic")
    doc.add_page(page_no=1, size=Size(width=612, height=792))
    for _ in range(count):
        doc.add_picture(image=ImageRef.from_pil(Image.new("RGB", size, (210, 30, 40)), dpi=72) if bitmap else None,
            prov=ProvenanceItem(page_no=1, bbox=BoundingBox(l=55, t=100, r=183, b=228, coord_origin=CoordOrigin.TOPLEFT), charspan=(0, 0)))
    return doc

def extract_document(doc):
    with mock.patch("docling.document_converter.DocumentConverter.convert", return_value=SimpleNamespace(status=ConversionStatus.SUCCESS, document=doc)):
        return worker.extract(str(source))

only_missing = extract_document(document(bitmap=False))
check("all-missing-is-covered-as-omitted-not-empty-complete", not only_missing["figures"] and len(only_missing["omissions"]) == 1)
ambiguous = document(bitmap=False)
ambiguous.pictures[0].prov.append(ambiguous.pictures[0].prov[0])
rejects("ambiguous-provenance-still-rejected", lambda: extract_document(ambiguous), "Figure count/provenance outside supported scope")
with mock.patch.object(PictureItem, "get_image", return_value=None):
    rejects("existing-image-reference-failure-not-silently-omitted", lambda: extract_document(document()), "Figure image missing or outside pixel budget")
rejects("pixel-budget-still-enforced", lambda: extract_document(document(size=(2001, 2000))), "Figure image missing or outside pixel budget")
rejects("33-verified-bitmaps-still-rejected", lambda: extract_document(document(count=33)), "Figure count/provenance outside supported scope")
rejects("missing-picture-budget-bounded", lambda: extract_document(document(count=129, bitmap=False)), "Picture item budget exceeded")
at_limit = document(count=32)
at_limit.add_picture(image=None, prov=at_limit.pictures[0].prov[0])
at_limit_report = extract_document(at_limit)
check("32-bitmaps-and-one-gap-preserve-bitmap-limit", len(at_limit_report["figures"]) == 32 and len(at_limit_report["omissions"]) == 1)
with mock.patch.object(worker.metadata, "version", return_value="0"):
    rejects("dependency-pin-still-enforced", lambda: worker.extract(str(source)), "Pinned Docling versions differ")
with mock.patch("docling.document_converter.DocumentConverter.convert", return_value=SimpleNamespace(status=ConversionStatus.FAILURE)):
    rejects("conversion-failure-still-rejected", lambda: worker.extract(str(source)), "Incomplete extraction")

class TooManyBytes:
    width = height = 128
    def save(self, output, format):
        output.write(b"x" * 1048577)

with mock.patch.object(PictureItem, "get_image", return_value=TooManyBytes()):
    rejects("png-byte-budget-still-enforced", lambda: extract_document(document()), "Image byte budget exceeded")
class AtByteLimit(TooManyBytes):
    def save(self, output, format):
        output.write(b"x" * 1048576)
with mock.patch.object(PictureItem, "get_image", return_value=AtByteLimit()):
    rejects("aggregate-image-byte-budget-still-enforced", lambda: extract_document(document(count=9)), "Image byte budget exceeded")
rejects("serialization-budget-still-enforced", lambda: worker.serialize_report({"x": "x" * (16 * 1024 * 1024)}), "Report outside budget")
invalid = out / "invalid.pdf"
invalid.write_bytes(b"not a PDF")
rejects("invalid-input-still-rejected", lambda: worker.extract(str(invalid)), "PDF input outside budget")
with mock.patch.object(worker.Path, "read_bytes", return_value=b"%PDF-" + b"x" * 1048576):
    rejects("input-byte-budget-still-enforced", lambda: worker.extract(str(source)), "PDF input outside budget")

if args.authorized_trial_copy:
    trial = worker.extract(str(args.authorized_trial_copy))
    check("authorized-trial-retains-real-bitmaps-and-explicit-gaps", bool(trial["figures"]) and bool(trial.get("omissions")))
    # Private local QA output only. Never add this derived report, images, or the trial PDF to Git.
    (out / "trial-report.private.json").write_bytes(worker.serialize_report(trial))
    (out / "trial-metadata.json").write_text(json.dumps(dict(sourceSha256=trial["sourceSha256"], figures=len(trial["figures"]),
        omissions=len(trial["omissions"]), pages=len(trial["layoutPages"])), indent=2), encoding="utf-8")
(out / "result.json").write_text(json.dumps(dict(passed=len(checks), synthetic=True, trialIncluded=bool(args.authorized_trial_copy)), indent=2))
