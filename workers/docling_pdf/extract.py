"""Extrae texto nativo de un PDF a un informe de páginas para Rag.Core."""

import argparse
import hashlib
import io
import json
import logging
import sys
from importlib import metadata
from pathlib import Path


VERSIONS = {"docling-slim": "2.139.0", "docling-core": "2.99.0", "docling-parse": "7.22.1"}
EXTRACTOR = "docling-native/2.139.0+core.2.99.0+parse.7.22.1"
STRUCTURED_EXTRACTOR = EXTRACTOR + "/structured.1"
MAX_SOURCE_BYTES = 1024 * 1024
MAX_TEXT_BYTES = 4 * 1024 * 1024
MAX_PAGES = 64
MAX_STRUCTURED_BLOCKS_PER_PAGE = 8192
MAX_STRUCTURED_BLOCKS_TOTAL = 65536
MAX_REPORT_BYTES = 16 * 1024 * 1024


class PdfInputError(ValueError):
    pass


def classify_item(label: str, item_type: str, level: int | None = None,
                  level_explicit: bool = False) -> tuple[str, int | None]:
    """Normalize explicit Docling item types without inferring structure from their text."""
    if item_type == "SectionHeaderItem" and label == "section_header":
        return "heading", level if level_explicit else None
    if item_type == "ListItem" and label == "list_item":
        return "list_item", None
    if label == "paragraph":
        return "paragraph", None
    return "other", None


def build_structured_blocks(page_text: str, items: list[dict],
                            attribution_ambiguous: bool = False) -> list[dict] | None:
    """Build literal UTF-8 locators from already page-attributed Docling items."""
    if attribution_ambiguous:
        return None

    blocks = []
    char_start = 0
    byte_start = 0
    for order, item in enumerate(items):
        text = item["text"]
        if not isinstance(text, str) or not text or page_text[char_start:char_start + len(text)] != text:
            raise PdfInputError("La estructura PDF no coincide con el texto literal de la página.")

        text_bytes = len(text.encode("utf-8"))
        blocks.append({
            "order": order,
            "kind": item["kind"],
            "text": text,
            "textUtf8Start": byte_start,
            "textUtf8Length": text_bytes,
            "headingLevel": item["heading_level"],
        })
        char_start += len(text)
        byte_start += text_bytes
        if order + 1 < len(items):
            if char_start >= len(page_text) or page_text[char_start] != "\n":
                raise PdfInputError("La estructura PDF no coincide con los separadores de página.")
            char_start += 1
            byte_start += 1

    if char_start != len(page_text):
        raise PdfInputError("La estructura PDF no cubre el texto literal completo de la página.")
    return blocks


def build_report_pages(page_numbers: list[int], items_by_page: dict[int, list[dict | str]],
                       structured: bool = False,
                       ambiguous_pages: set[int] | None = None) -> list[dict]:
    """Assemble page text in legacy order and optionally attach explicit block locators.

    ``ambiguous_pages`` is for callers that have valid page text but cannot safely attribute its
    block boundaries. The production extractor still rejects ambiguous source-page provenance.
    """
    ambiguous_pages = ambiguous_pages or set()
    if structured:
        total_blocks = 0
        for page in page_numbers:
            count = len(items_by_page[page])
            if count > MAX_STRUCTURED_BLOCKS_PER_PAGE:
                raise PdfInputError("La página PDF excede el límite de 8192 bloques estructurados.")
            total_blocks += count
        if total_blocks > MAX_STRUCTURED_BLOCKS_TOTAL:
            raise PdfInputError("El documento PDF excede el límite de 65536 bloques estructurados.")

    pages = []
    for page in page_numbers:
        items = items_by_page[page]
        text = "\n".join(item["text"] for item in items) if structured else "\n".join(items)
        record = {"page": page, "text": text}
        if structured:
            record["structuredBlocks"] = build_structured_blocks(
                text, items, attribution_ambiguous=page in ambiguous_pages,
            )
        pages.append(record)
    return pages


def serialize_report(report: dict, structured: bool = False) -> bytes:
    payload = json.dumps(report, ensure_ascii=False, separators=(",", ":")).encode("utf-8")
    if structured and len(payload) + 1 > MAX_REPORT_BYTES:
        raise PdfInputError("El informe PDF estructurado excede el límite de 16 MiB.")
    return payload


def _explicit_field(item: object, name: str) -> bool:
    fields = getattr(item, "model_fields_set", None)
    if fields is None:
        fields = getattr(item, "__pydantic_fields_set__", ())
    return name in fields


def _structured_item(item: object, section_header_type: type, list_item_type: type) -> dict:
    label = getattr(item, "label", "")
    label = getattr(label, "value", label)
    if isinstance(item, section_header_type):
        item_type = "SectionHeaderItem"
    elif isinstance(item, list_item_type):
        item_type = "ListItem"
    else:
        item_type = type(item).__name__

    level = getattr(item, "level", None)
    kind, heading_level = classify_item(
        str(label), item_type, level=level,
        level_explicit=item_type == "SectionHeaderItem" and _explicit_field(item, "level"),
    )
    return {"text": item.text, "kind": kind, "heading_level": heading_level}


def extract(path: Path, structured: bool = False) -> dict:
    if not path.is_file() or path.suffix.lower() != ".pdf":
        raise PdfInputError("Seleccione un archivo PDF local.")
    with path.open("rb") as source:
        content = source.read(MAX_SOURCE_BYTES + 1)
    if len(content) > MAX_SOURCE_BYTES or not content.startswith(b"%PDF-"):
        raise PdfInputError("El archivo excede el límite de 1 MiB o carece de cabecera PDF.")
    if any(metadata.version(package) != required for package, required in VERSIONS.items()):
        raise PdfInputError("Las versiones instaladas difieren del perfil fijado.")

    from docling.datamodel.base_models import ConversionStatus, DocumentStream, InputFormat
    from docling.datamodel.pipeline_options import NativePdfPipelineOptions
    from docling.document_converter import DocumentConverter, NativePdfFormatOption
    from docling_core.types.doc import ListItem, SectionHeaderItem, TextItem

    options = NativePdfPipelineOptions(
        parser_threads=1, generate_page_images=False, generate_picture_images=False,
        enable_remote_services=False, allow_external_plugins=False, document_timeout=60,
    )
    converter = DocumentConverter(
        allowed_formats=[InputFormat.PDF],
        format_options={InputFormat.PDF: NativePdfFormatOption(pipeline_options=options)},
    )
    result = converter.convert(
        DocumentStream(name="selected.pdf", stream=io.BytesIO(content)), max_num_pages=MAX_PAGES,
    )
    if result.status != ConversionStatus.SUCCESS:
        raise PdfInputError("La extracción PDF no terminó de forma completa.")
    numbers = sorted(result.document.pages)
    if not 1 <= len(numbers) <= MAX_PAGES or numbers != list(range(1, result.input.page_count + 1)):
        raise PdfInputError("La extracción PDF no conservó la secuencia completa de páginas.")
    lines = {page: [] for page in numbers}
    total = 0
    structured_block_count = 0
    for item, _ in result.document.iterate_items():
        if not isinstance(item, TextItem) or not item.text:
            continue
        pages = {p.page_no for p in item.prov}
        if len(pages) != 1 or not pages.issubset(lines):
            raise PdfInputError("El extractor devolvió texto sin una página de origen inequívoca.")
        total += len(item.text.encode("utf-8")) + 1
        if total > MAX_TEXT_BYTES:
            raise PdfInputError("El texto extraído excede el presupuesto.")
        page = next(iter(pages))
        if structured:
            if len(lines[page]) >= MAX_STRUCTURED_BLOCKS_PER_PAGE:
                raise PdfInputError("La página PDF excede el límite de 8192 bloques estructurados.")
            if structured_block_count >= MAX_STRUCTURED_BLOCKS_TOTAL:
                raise PdfInputError("El documento PDF excede el límite de 65536 bloques estructurados.")
            lines[page].append(_structured_item(item, SectionHeaderItem, ListItem))
            structured_block_count += 1
        else:
            lines[page].append(item.text)

    return {
        "extractor": STRUCTURED_EXTRACTOR if structured else EXTRACTOR,
        "sourceSha256": hashlib.sha256(content).hexdigest(),
        "pages": build_report_pages(numbers, lines, structured=structured),
    }


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("pdf", type=Path)
    parser.add_argument("--structured", action="store_true",
                        help="Incluye bloques Docling explícitos y localizadores UTF-8.")
    args = parser.parse_args()
    path = args.pdf
    logging.disable(logging.CRITICAL)
    try:
        report = extract(path, structured=args.structured)
        payload = serialize_report(report, structured=args.structured)
    except metadata.PackageNotFoundError:
        print("Faltan paquetes del perfil Docling PDF.", file=sys.stderr)
        return 2
    except PdfInputError as error:
        print(str(error), file=sys.stderr)
        return 2
    except Exception:
        print("El extractor no pudo convertir el PDF.", file=sys.stderr)
        return 2
    sys.stdout.buffer.write(payload + b"\n")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
