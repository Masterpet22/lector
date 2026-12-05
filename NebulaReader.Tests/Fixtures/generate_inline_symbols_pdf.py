"""Generate inline_symbols_regression.pdf for adaptive PDF image order regression tests.

Page 1 reproduces the exact geometry of the three small inline symbols (17x15 px,
12.24x11.52 pt) alongside postscripts, a narrow indented verse block, and a
right-aligned closing line (modeled after page 181 of El Senor de los Anillos)
using negative-Y CTM scaling without depending on the full book.

Page 2 reproduces two inline symbols of slightly different heights on the same
baseline inside a single line of text (one between words and one before a period).

Page 3 verifies soft-mask/alpha transparency preservation on a block illustration
and left-to-right ordering of three standalone symbols sharing a baseline with
different top heights.
"""
from io import BytesIO
from pathlib import Path

from PIL import Image, ImageDraw
from reportlab import rl_config
from reportlab.lib.utils import ImageReader
from reportlab.pdfgen import canvas

rl_config.useA85 = 0


def make_jpeg_symbol(size: tuple[int, int], fill: tuple[int, int, int]) -> ImageReader:
    img = Image.new("RGB", size, (255, 255, 255))
    draw = ImageDraw.Draw(img)
    w, h = size
    draw.rectangle((2, 2, w - 3, h - 3), fill=fill)
    buf = BytesIO()
    img.save(buf, format="JPEG", quality=92)
    buf.seek(0)
    return ImageReader(buf)


def make_transparent_illustration() -> ImageReader:
    img = Image.new("RGBA", (120, 48), (0, 0, 0, 0))
    draw = ImageDraw.Draw(img)
    draw.rounded_rectangle((20, 8, 100, 40), radius=8, fill=(40, 120, 220, 255))
    buf = BytesIO()
    img.save(buf, format="PNG")
    buf.seek(0)
    return ImageReader(buf)


def draw_with_negative_y_ctm(pdf: canvas.Canvas, reader: ImageReader,
                             left: float, bottom: float, width: float, height: float) -> None:
    """Place an image using a negative-Y transformation matrix as seen in the source PDF."""
    pdf.saveState()
    pdf.transform(1, 0, 0, -1, 0, 841.89)
    flipped_y = 841.89 - bottom - height
    pdf.drawImage(reader, left, flipped_y, width=width, height=height)
    pdf.restoreState()


def main() -> None:
    target = Path(__file__).with_name("inline_symbols_regression.pdf")
    pdf = canvas.Canvas(str(target), pagesize=(595.28, 841.89))

    sym1 = make_jpeg_symbol((17, 15), (210, 35, 35))
    sym2 = make_jpeg_symbol((17, 15), (35, 165, 55))
    sym3 = make_jpeg_symbol((17, 15), (35, 75, 215))

    # --- Page 1: Exact layout geometry of page 181 (three trailing inline symbols) ---
    pdf.setFont("Times-Roman", 13.5)
    line0 = "PS. Do not use it again for any reason whatsoever! Do not travel by night!"
    pdf.drawString(85.99, 778.51, line0)
    line0_end = 85.99 + pdf.stringWidth(line0, "Times-Roman", 13.5)
    draw_with_negative_y_ctm(pdf, sym1, line0_end + 3.5, 778.51, 12.24, 11.52)

    pdf.drawString(85.99, 759.79, "PPS. Make sure he is the real guide. Many strange people walk along the")
    line2 = "open roads. The true name of the ranger guide is Strider the faithful."
    pdf.drawString(64.40, 741.06, line2)
    line2_end = 64.40 + pdf.stringWidth(line2, "Times-Roman", 13.5)
    draw_with_negative_y_ctm(pdf, sym2, line2_end + 3.8, 741.06, 12.24, 11.52)

    # Narrow indented verse block (right edge ~300, left of sym1/sym2)
    verses = [
        "All that is gold does not glitter,",
        "not all those who wander are lost;",
        "the old that is strong does not wither,",
        "deep roots are not reached by the frost.",
    ]
    for idx, verse in enumerate(verses):
        pdf.drawString(85.99, 712.26 - idx * 18.72, verse)

    pdf.drawString(85.99, 552.38, "PPPS. I hope the innkeeper sends this swiftly. Good soul, though")
    pdf.drawString(64.40, 533.65, "his memory is a lumber-room. What you need always sits at the")
    pdf.drawString(64.40, 514.93, "bottom. If he forgets, I shall roast him slowly.")

    # Right-aligned closing greeting with trailing inline symbol
    farewell = "Farewell!"
    pdf.drawString(463.0, 496.20, farewell)
    farewell_end = 463.0 + pdf.stringWidth(farewell, "Times-Roman", 13.5)
    draw_with_negative_y_ctm(pdf, sym3, farewell_end + 3.6, 496.20, 12.24, 11.52)

    pdf.drawString(71.60, 463.08, "The traveler read the letter in silence and passed it to his friends.")
    pdf.drawString(50.00, 444.35, "He waited calmly for an answer while the warm candle burned steadily on the wooden table.")
    pdf.showPage()

    # --- Page 2: Two inline symbols on the same baseline inside one line ---
    sym_left = make_jpeg_symbol((19, 13), (200, 110, 20))
    sym_right = make_jpeg_symbol((17, 15), (140, 40, 190))

    pdf.setFont("Times-Roman", 13.5)
    pdf.drawString(50.0, 759.79, "Before the door stood crates of fireworks of many shapes and sizes,")
    pdf.drawString(50.0, 722.34, "all marked with a large G")
    pdf.drawImage(sym_left, 235.73, 722.34, width=13.68, height=9.36)
    pdf.drawString(252.76, 722.34, "red and the elven rune,")
    pdf.drawImage(sym_right, 385.0, 722.34, width=12.24, height=11.52)
    pdf.drawString(398.2, 722.34, ".")
    pdf.drawString(50.0, 703.62, "That was the wizard's mark, naturally, recognized across the valley.")
    pdf.showPage()

    # --- Page 3: Transparent block illustration + row of 3 standalone symbols ---
    pdf.setFont("Times-Roman", 13.5)
    pdf.drawString(50.0, 740.0, "Above the transparent emblem lies the opening paragraph of this note.")
    pdf.drawImage(make_transparent_illustration(), 200.0, 650.0, width=160.0, height=64.0, mask="auto")
    pdf.drawString(50.0, 610.0, "Between the emblem and the ornament row sits this middle paragraph.")

    # Three standalone symbols on the same baseline (Bottom=540) with varying Top heights:
    # Middle is tallest (Top=555), right is second (Top=552), left is shortest (Top=550).
    pdf.drawImage(sym1, 180.0, 540.0, width=14.0, height=10.0)
    pdf.drawImage(sym2, 260.0, 540.0, width=14.0, height=15.0)
    pdf.drawImage(sym3, 340.0, 540.0, width=14.0, height=12.0)

    pdf.drawString(50.0, 490.0, "Below the three standalone symbols the closing paragraph continues.")
    pdf.showPage()

    pdf.save()
    print(target)


if __name__ == "__main__":
    main()
