import sys,zlib,json,hashlib
from pathlib import Path
out=Path(sys.argv[1]);out.mkdir(parents=True,exist_ok=False)
objects=[b'',b'',b'<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>']
red=zlib.compress(bytes([210,30,40])*128*128)
objects.append(b'<< /Type /XObject /Subtype /Image /Width 128 /Height 128 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length '+str(len(red)).encode()+b' >>\nstream\n'+red+b'\nendstream')
mask=zlib.compress(bytes([0xAA,0x55])*4)
objects.append(b'<< /Type /XObject /Subtype /Image /Width 8 /Height 8 /ImageMask true /BitsPerComponent 1 /Decode [0 1] /Filter /FlateDecode /Length '+str(len(mask)).encode()+b' >>\nstream\n'+mask+b'\nendstream')
objects.append(b'<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 3 0 R >> /XObject << /Im1 4 0 R /Mask1 5 0 R >> >> /Contents 7 0 R >>')
stream=b'BT /F1 20 Tf 55 720 Td (Producto: Control Mascara) Tj ET\nBT /F1 12 Tf 55 690 Td (Codigo: MASK30) Tj ET\nq 150 0 0 120 55 510 cm /Im1 Do Q\nBT /F1 12 Tf 55 488 Td (Figura Control Mascara) Tj ET\nq 0 0 1 rg 60 0 0 60 300 520 cm /Mask1 Do Q\nBT /F1 12 Tf 55 430 Td (FICTICIO - control de bitmap y mascara sin raster) Tj ET\n'
objects.append(b'<< /Length '+str(len(stream)).encode()+b' >>\nstream\n'+stream+b'endstream')
objects[0]=b'<< /Type /Catalog /Pages 2 0 R >>';objects[1]=b'<< /Type /Pages /Kids [6 0 R] /Count 1 >>'
content=b'%PDF-1.4\n';offsets=[0]
for n,obj in enumerate(objects,1):offsets.append(len(content));content+=str(n).encode()+b' 0 obj\n'+obj+b'\nendobj\n'
xref=len(content);content+=f'xref\n0 {len(objects)+1}\n0000000000 65535 f \n'.encode()+b''.join(f'{n:010d} 00000 n \n'.encode() for n in offsets[1:])+f'trailer\n<< /Size {len(objects)+1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n'.encode()
(out/'bitmap-mask.pdf').write_bytes(content);(out/'manifest.json').write_text(json.dumps({'synthetic':True,'page':1,'name':'Control Mascara','code':'MASK30','sha256':hashlib.sha256(content).hexdigest(),'expectedBitmapRgb':[210,30,40]},indent=2))
