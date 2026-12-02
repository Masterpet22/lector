"""Regenerate mixed_reflow_fixed.epub with an illustrated reflow and fixed chapter."""
from io import BytesIO
from pathlib import Path
from zipfile import ZipFile, ZIP_DEFLATED, ZIP_STORED

from PIL import Image, ImageDraw

target = Path(__file__).with_name("mixed_reflow_fixed.epub")
picture = Image.new("RGB", (240, 120), "white")
draw = ImageDraw.Draw(picture)
draw.rectangle((0, 0, 79, 119), fill=(230, 25, 45))
draw.rectangle((80, 0, 159, 119), fill=(30, 180, 75))
draw.rectangle((160, 0, 239, 119), fill=(35, 85, 230))
png = BytesIO()
picture.save(png, format="PNG")

with ZipFile(target, "w") as epub:
    epub.writestr("mimetype", "application/epub+zip", compress_type=ZIP_STORED)
    epub.writestr("META-INF/container.xml", "<container><rootfiles><rootfile full-path='OEBPS/content.opf'/></rootfiles></container>", compress_type=ZIP_DEFLATED)
    epub.writestr("OEBPS/content.opf", """<package xmlns:dc='http://purl.org/dc/elements/1.1/'><metadata>
      <dc:title>Lectura fase 3</dc:title><dc:creator>Prueba local</dc:creator><dc:language>es</dc:language>
      <meta property='rendition:layout' refines='#fixed'>pre-paginated</meta>
      </metadata><manifest><item id='chapter' href='chapter.xhtml' media-type='application/xhtml+xml'/>
      <item id='fixed' href='fixed.xhtml' media-type='application/xhtml+xml'/>
      <item id='nav' href='nav.xhtml' media-type='application/xhtml+xml' properties='nav'/>
      <item id='image' href='color.png' media-type='image/png'/></manifest>
      <spine><itemref idref='chapter'/><itemref idref='fixed'/></spine></package>""", compress_type=ZIP_DEFLATED)
    epub.writestr("OEBPS/nav.xhtml", "<html xmlns:epub='http://www.idpf.org/2007/ops'><body><nav epub:type='toc'><ol><li><a href='chapter.xhtml'>Texto</a></li><li><a href='fixed.xhtml'>Fijo</a></li></ol></nav></body></html>", compress_type=ZIP_DEFLATED)
    epub.writestr("OEBPS/chapter.xhtml", """<html><head><style>body{background-color:white}p{color:#29233c}</style></head><body>
      <h1>Capítulo ajustable</h1><p>El tamaño y la familia de letras pueden cambiar.</p>
      <p>Esta ilustración debe conservar el rojo, el verde y el azul.</p>
      <img src='color.png'/>
      <p>El pasaje continúa después de la ilustración.</p>""" +
      "".join(f"<p>Pasaje de prueba {n}. El lector conserva esta posición tras cambiar el estilo.</p>" for n in range(1, 31)) +
      "</body></html>", compress_type=ZIP_DEFLATED)
    epub.writestr("OEBPS/fixed.xhtml", "<html><head><meta name='viewport' content='width=700,height=1000'/></head><body style='margin:0'><p style='position:absolute;top:30px;left:30px'>Diseño fijo</p><img src='color.png' style='position:absolute;top:100px;left:30px;width:500px'/></body></html>", compress_type=ZIP_DEFLATED)
    epub.writestr("OEBPS/color.png", png.getvalue(), compress_type=ZIP_DEFLATED)
print(target)
