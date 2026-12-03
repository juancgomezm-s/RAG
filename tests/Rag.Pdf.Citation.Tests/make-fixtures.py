"""Own synthetic revisions: stable logical filename/title, changed page/text/bitmap."""
import hashlib,json,sys,zlib
from pathlib import Path
root=Path(sys.argv[1]);root.mkdir(parents=True,exist_ok=False)

def pdf(page_count,code,color):
    objects=[b'',b'',b'<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>']
    image=zlib.compress(bytes(color)*128*128)
    objects.append(b'<< /Type /XObject /Subtype /Image /Width 128 /Height 128 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length '+str(len(image)).encode()+b' >>\nstream\n'+image+b'\nendstream')
    kids=[]
    for page in range(1,page_count+1):
        number=len(objects)+1;kids.append(number)
        objects.append(b'<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> /XObject << /Im1 4 0 R >> >> /Contents '+str(number+1).encode()+b' 0 R >>')
        if page==page_count:stream=(f'BT /F1 20 Tf 55 720 Td (Producto: Prisma Control) Tj ET\nBT /F1 12 Tf 55 690 Td (Codigo: {code}) Tj ET\nq 150 0 0 120 55 510 cm /Im1 Do Q\nBT /F1 12 Tf 55 488 Td (Figura Prisma Control) Tj ET\n').encode()
        else:stream=f'BT /F1 12 Tf 55 720 Td (Control de paginacion {page}) Tj ET\n'.encode()
        objects.append(b'<< /Length '+str(len(stream)).encode()+b' >>\nstream\n'+stream+b'endstream')
    objects[0]=b'<< /Type /Catalog /Pages 2 0 R >>'
    objects[1]=b'<< /Type /Pages /Kids ['+b' '.join(str(n).encode()+b' 0 R' for n in kids)+b'] /Count '+str(page_count).encode()+b' >>'
    content=b'%PDF-1.4\n';offsets=[0]
    for n,obj in enumerate(objects,1):offsets.append(len(content));content+=str(n).encode()+b' 0 obj\n'+obj+b'\nendobj\n'
    xref=len(content);content+=f'xref\n0 {len(objects)+1}\n0000000000 65535 f \n'.encode()+b''.join(f'{n:010d} 00000 n \n'.encode() for n in offsets[1:])+f'trailer\n<< /Size {len(objects)+1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n'.encode()
    return content

manifest=[]
for version,page,code,color in [('v1',2,'ZX30',[210,30,40]),('v2',3,'ZX45',[30,100,210])]:
    content=pdf(page,code,color);(root/(version+'.pdf')).write_bytes(content)
    manifest.append(dict(version=version,page=page,code=code,rgb=color,sha256=hashlib.sha256(content).hexdigest()))
(root/'manifest.json').write_text(json.dumps(manifest,indent=2),encoding='utf-8')
