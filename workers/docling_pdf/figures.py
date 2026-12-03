"""Opt-in bitmap evidence from the pinned, local, model-free Docling pipeline."""
import base64, hashlib, io, json, logging, sys
from pathlib import Path
from importlib import metadata

VERSION = "docling-pdf-figures/1"
VERSIONS = {"docling-slim": "2.139.0", "docling-core": "2.99.0", "docling-parse": "7.22.1"}

def extract(path):
    content = Path(path).read_bytes()
    if not 0 < len(content) <= 1048576 or not content.startswith(b"%PDF-"):
        raise ValueError("PDF input outside budget")
    if any(metadata.version(k) != v for k, v in VERSIONS.items()):
        raise ValueError("Pinned Docling versions differ")
    from docling.datamodel.base_models import ConversionStatus, DocumentStream, InputFormat
    from docling.datamodel.pipeline_options import NativePdfPipelineOptions
    from docling.document_converter import DocumentConverter, NativePdfFormatOption
    from docling_core.types.doc import PictureItem, TextItem
    options = NativePdfPipelineOptions(parser_threads=1, generate_page_images=False,
        generate_picture_images=True, enable_remote_services=False,
        allow_external_plugins=False, document_timeout=60)
    result = DocumentConverter(allowed_formats=[InputFormat.PDF],format_options={
        InputFormat.PDF: NativePdfFormatOption(pipeline_options=options)}).convert(
        DocumentStream(name="selected.pdf",stream=io.BytesIO(content)),max_num_pages=64)
    if result.status != ConversionStatus.SUCCESS:
        raise ValueError("Incomplete extraction")
    doc = result.document
    items = [i for i, _ in doc.iterate_items()]
    layout_pages = []
    total_blocks = total_text = 0
    for number, page in sorted(doc.pages.items()):
        blocks = []; offset = 0; texts = []
        for item in items:
            if not isinstance(item, TextItem) or not item.text:
                continue
            if len(item.prov) != 1:
                raise ValueError("Ambiguous layout provenance")
            prov = item.prov[0]
            if prov.page_no != number:
                continue
            box = prov.bbox.to_top_left_origin(page_height=page.size.height)
            length = len(item.text.encode("utf-8"))
            if len(blocks) >= 512 or length > 8192:
                raise ValueError("Layout block budget exceeded")
            label = getattr(item.label, "value", item.label)
            blocks.append(dict(id=f"page-{number}-block-{len(blocks)+1}",text=item.text,
                textUtf8Start=offset,textUtf8Length=length,
                region=[box.l,box.t,box.r,box.b],kind="heading" if label=="section_header" else "native-text"))
            texts.append(item.text); offset += length + 1
        text = "\n".join(texts); total_text += len(text.encode("utf-8")); total_blocks += len(blocks)
        if total_text > 1048576 or total_blocks > 4096:
            raise ValueError("Layout report budget exceeded")
        layout_pages.append(dict(page=number,width=page.size.width,height=page.size.height,text=text,blocks=blocks))
    figures, omissions, total = [], [], 0
    pictures = [i for i in items if isinstance(i, PictureItem)]
    if len(pictures) > 128:
        raise ValueError("Picture item budget exceeded")
    for number, picture in enumerate(pictures, 1):
        if len(picture.prov) != 1:
            raise ValueError("Figure count/provenance outside supported scope")
        prov = picture.prov[0]
        page = doc.pages[prov.page_no]
        box = prov.bbox.to_top_left_origin(page_height=page.size.height)
        image = picture.get_image(doc)
        if image is None and picture.image is None and page.image is None:
            # Native parsing can return a bitmap resource (for example an image mask) without
            # decoded pixels. Keep its exact provenance as missing; never fabricate a crop or
            # discard the other verified bitmaps of the PDF.
            omissions.append(dict(id=f"picture-{number}", page=prov.page_no,
                region=[box.l,box.t,box.r,box.b],pageWidth=page.size.width,pageHeight=page.size.height,
                reason="bitmap-unavailable"))
            continue
        if len(figures) >= 32:
            raise ValueError("Figure count/provenance outside supported scope")
        if image is None or image.width * image.height > 4000000:
            raise ValueError("Figure image missing or outside pixel budget")
        # No guessed semantic caption: nearest literal text is identified as nearby-text.
        candidates = []
        for item in items:
            if not isinstance(item, TextItem) or not item.text or len(item.prov) != 1:
                continue
            p = item.prov[0]
            if p.page_no != prov.page_no:
                continue
            b = p.bbox.to_top_left_origin(page_height=page.size.height)
            if -1 <= b.t - box.b <= 72 and b.l < box.r and b.r > box.l:
                candidates.append((b.t - box.b, item.text))
        caption = picture.caption_text(doc)
        kind = "caption" if caption else "nearby-text"
        if not caption:
            caption = min(candidates, default=(0, ""), key=lambda x:x[0])[1]
        if len(caption) > 2048:
            raise ValueError("Caption outside budget")
        output = io.BytesIO(); image.save(output, format="PNG")
        png = output.getvalue(); total += len(png)
        if len(png) > 1048576 or total > 8388608:
            raise ValueError("Image byte budget exceeded")
        figures.append(dict(id=f"figure-{len(figures)+1}", page=prov.page_no,
            region=[box.l,box.t,box.r,box.b],pageWidth=page.size.width,pageHeight=page.size.height,
            caption=caption,captionKind=kind,sha256=hashlib.sha256(png).hexdigest(),
            pngBase64=base64.b64encode(png).decode("ascii")))
    report = dict(version=VERSION,sourceSha256=hashlib.sha256(content).hexdigest(),figures=figures,
        layoutVersion="pdf-catalog-layout/1",layoutPages=layout_pages,
        scope="Embedded bitmaps only; nearby text is not a semantic interpretation. No OCR or models.")
    if omissions:
        report["omissions"] = omissions
    return report

def serialize_report(report):
    payload = json.dumps(report,ensure_ascii=False).encode("utf-8")
    if len(payload)>16*1024*1024:
        raise ValueError("Report outside budget")
    return payload

if __name__ == "__main__":
    logging.disable(logging.CRITICAL)
    try:
        payload = serialize_report(extract(sys.argv[1]))
        sys.stdout.buffer.write(payload)
    except Exception as e:
        print(type(e).__name__+": figure extraction failed",file=sys.stderr); sys.exit(2)
