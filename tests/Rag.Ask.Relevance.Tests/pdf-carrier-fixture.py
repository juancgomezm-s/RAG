"""Own native-PDF carrier cases. Standard library only; no network or third-party corpus."""
import importlib.util
import json
import sys
from pathlib import Path


def main():
    if len(sys.argv) != 2:
        raise SystemExit("usage: pdf-carrier-fixture.py NEW_DIRECTORY")
    root = Path(sys.argv[1])
    root.mkdir(parents=True, exist_ok=False)
    spec = importlib.util.spec_from_file_location("native", Path(__file__).with_name("native-pdf-fixture.py"))
    native = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(native)
    cases = [
        ("continuation", "Aurora", "Aurora contiene avena.", ["avena"], []),
        ("alias", "Nébula", "Nébula es el nombre abreviado de Nébula Max.\nNébula Max contiene linaza.", ["linaza"], []),
        ("shared", "Terraluz", "Terraluz y Terraluz Mini contienen cebada.", ["cebada"], []),
        ("exclusive", "Terraluz", "Terraluz y Terraluz Mini se presentan en polvo;\nsolo Terraluz Mini contiene cebada.", [], ["Terraluz contiene cebada", "Terraluz incluye cebada", "Terraluz tiene cebada"]),
        ("ambiguous", "Lago Verde", "Lago Verde o Lago Verde Mini contiene chía.", [], ["Lago Verde contiene chía", "Lago Verde tiene chía"]),
    ]
    for name, title, second, required, forbidden in cases:
        target = root / name
        target.mkdir()
        pages = [[(title, 20), ("• Bebida de cacao.", 12), ("• En polvo.", 12),
                  ("nubelia", 20), ("• Contiene vainilla.", 12)],
                 [(title, 20)] + [(line, 12) for line in second.split("\n")]]
        (target / "catalog.pdf").write_bytes(native.pdf(pages))
        expectation = dict(question=f"¿Qué es {title}?", required=["bebida de cacao"] + required,
                           forbidden=["vainilla"] + forbidden, synthetic=True)
        if required:
            expectation["page"] = 2
        (target / "expectation.json").write_text(json.dumps(expectation, ensure_ascii=False, indent=2), encoding="utf-8")


if __name__ == "__main__":
    main()
