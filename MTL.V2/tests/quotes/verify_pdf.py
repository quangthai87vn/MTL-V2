"""Verify actual quote PDF responses, separate from HTTP scenario generation."""

from pathlib import Path
import sys
import pypdfium2 as pdf

folder = Path(sys.argv[1])


def inspect(name):
    doc = pdf.PdfDocument(folder / name)
    pages = []
    for i, page in enumerate(doc):
        text = page.get_textpage().get_text_range()
        pages.append(text)
        assert f"{i + 1} / {len(doc)}" in text
        assert abs(page.get_width() - 595) < 1 and abs(page.get_height() - 842) < 1
        page.render(scale=1.25).to_pil().save(folder / f"{name}-{i + 1}.png")
    print(name, len(doc))
    return pages


for count in [1, 10, 30]:
    pages = inspect(f"test{count}.pdf")
    full = " ".join(pages)
    assert full.count("TỔNG BÁO GIÁ") == 1 and "TỔNG BÁO GIÁ" in pages[-1]
    assert all("Sản phẩm và cấu hình" in page for page in pages)
    assert f"{360000 * count:,}".replace(",", ".") + " đ" in pages[-1]
    assert full.count("Túi chống sốc 14 inch") == count
    positions = [full.index(f"Dòng {i + 1:02}") for i in range(count)]
    assert positions == sorted(positions)
assert "NHÁP" in inspect("draft.pdf")[0]
assert "NHÁP" not in inspect("issued.pdf")[0]
