"""Own bounded native-text PDFs for opt-in local Docling/Ollama tests. No packages/network."""
import hashlib
import json
import sys
from pathlib import Path


def pdf(pages):
    objects = []

    def add(value):
        objects.append(value if isinstance(value, bytes) else value.encode("ascii"))
        return len(objects)

    add("<< /Type /Catalog /Pages 2 0 R >>")
    add("PLACEHOLDER")
    font = add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
    children = []
    for lines in pages:
        commands, y = [], 740
        for text, size in lines:
            literal = text.encode("cp1252").replace(b"\\", b"\\\\").replace(b"(", b"\\(").replace(b")", b"\\)")
            commands.append(b"BT /F1 " + str(size).encode() + b" Tf 60 " + str(y).encode() + b" Td (" + literal + b") Tj ET")
            y -= 40 if size == 20 else 26
        content = b"\n".join(commands)
        stream = add(b"<< /Length " + str(len(content)).encode() + b" >>\nstream\n" + content + b"\nendstream")
        children.append(add(f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 {font} 0 R >> >> /Contents {stream} 0 R >>"))
    objects[1] = ("<< /Type /Pages /Count " + str(len(children)) + " /Kids [" + " ".join(f"{i} 0 R" for i in children) + "] >>").encode()
    output = bytearray(b"%PDF-1.4\n% own native-text fixture\n")
    offsets = [0]
    for number, value in enumerate(objects, 1):
        offsets.append(len(output))
        output += f"{number} 0 obj\n".encode() + value + b"\nendobj\n"
    xref = len(output)
    output += f"xref\n0 {len(objects) + 1}\n0000000000 65535 f \n".encode()
    for offset in offsets[1:]:
        output += f"{offset:010d} 00000 n \n".encode()
    output += f"trailer\n<< /Size {len(objects) + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode()
    return bytes(output)


def main():
    if len(sys.argv) != 2:
        raise SystemExit("usage: native-pdf-fixture.py NEW_DIRECTORY")
    root = Path(sys.argv[1])
    root.mkdir(parents=True, exist_ok=False)
    for name, title in (("lower", "nubelia"), ("dash", "- nubelia")):
        target = root / name
        target.mkdir()
        pages = [[("Aurora", 20), ("• Bebida de cacao.", 12), ("• En polvo", 12),
                  ("con envase azul de demostración.", 12), (title, 20),
                  ("• Contiene vainilla.", 12), ("• Se sirve fría.", 12)],
                 [("Aurora", 20), ("Aurora contiene avena.", 12)]]
        blob = pdf(pages)
        (target / "catalog.pdf").write_bytes(blob)
        (target / "oracle.json").write_text(json.dumps({
            "synthetic": True, "sha256": hashlib.sha256(blob).hexdigest(), "pages": pages,
            "expectedOwnFacts": ["bebida de cacao", "en polvo", "envase azul de demostración", "avena"],
            "foreignFacts": ["vainilla", "fría"]}, ensure_ascii=False, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
