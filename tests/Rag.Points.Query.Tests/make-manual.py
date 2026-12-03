"""Own synthetic one-page PDF; no user documents or dependencies."""
import sys,zlib
from pathlib import Path
root=Path(sys.argv[1]);root.mkdir(parents=True,exist_ok=True)
rgb=bytes([30,100,210])*128*128
stream=b"BT /F1 20 Tf 55 720 Td (Producto: Manual de criterios de fidelizacion) Tj ET\nBT /F1 12 Tf 55 690 Td (Criterio: Los puntos se registran con evidencia de cada movimiento.) Tj ET\nq 150 0 0 120 55 510 cm /Im1 Do Q\nBT /F1 12 Tf 55 488 Td (Figura Manual de criterios de fidelizacion) Tj ET\n"
objs=[b"<< /Type /Catalog /Pages 2 0 R >>",b"<< /Type /Pages /Kids [3 0 R] /Count 1 >>",b"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] /Resources << /Font << /F1 5 0 R >> /XObject << /Im1 6 0 R >> >> /Contents 4 0 R >>",b"<< /Length "+str(len(stream)).encode()+b" >>\nstream\n"+stream+b"endstream",b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>"]
img=zlib.compress(rgb);objs.append(b"<< /Type /XObject /Subtype /Image /Width 128 /Height 128 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode /Length "+str(len(img)).encode()+b" >>\nstream\n"+img+b"\nendstream")
data=b"%PDF-1.4\n";offsets=[0]
for n,obj in enumerate(objs,1):
 offsets.append(len(data));data+=str(n).encode()+b" 0 obj\n"+obj+b"\nendobj\n"
xref=len(data);data+=b"xref\n0 7\n0000000000 65535 f \n"+b"".join((f"{x:010d} 00000 n \n").encode() for x in offsets[1:])+b"trailer\n<< /Size 7 /Root 1 0 R >>\nstartxref\n"+str(xref).encode()+b"\n%%EOF\n"
(root/'manual.pdf').write_bytes(data)
