"""Regenerate mixed_and_scanned.pdf with Pillow and ReportLab."""
from pathlib import Path
from io import BytesIO

from PIL import Image, ImageDraw
from reportlab.lib.utils import ImageReader
from reportlab.pdfgen import canvas

target = Path(__file__).with_name("mixed_and_scanned.pdf")
illustration = Image.new("RGB", (240, 120), "white")
draw = ImageDraw.Draw(illustration)
draw.rectangle((0, 0, 79, 119), fill=(230, 25, 45))
draw.rectangle((80, 0, 159, 119), fill=(30, 180, 75))
draw.rectangle((160, 0, 239, 119), fill=(35, 85, 230))

pdf = canvas.Canvas(str(target), pagesize=(600, 800))
pdf.setFont("Helvetica", 16)
pdf.drawString(40, 735, "Mixed text and color image")
pdf.setFont("Helvetica", 12)
pdf.drawString(40, 700, "The following illustration has original color pixels.")
pdf.drawImage(ImageReader(illustration), 40, 535, width=240, height=120)
pdf.drawString(40, 505, "Text continues below the illustration.")
pdf.showPage()

scanned = Image.new("RGB", (600, 800), "white")
draw = ImageDraw.Draw(scanned)
draw.text((40, 60), "Scanned page without text layer", fill="black")
draw.rectangle((40, 120, 560, 680), outline=(30, 80, 180), width=5)
pdf.drawImage(ImageReader(scanned), 0, 0, width=600, height=800)
pdf.showPage()
pdf.save()
print(target)
