"""Verify actual quote PDF responses, separate from HTTP scenario generation."""

from pathlib import Path
import sys
import json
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
    if count == 1:
        assert len(pages) == 1
    full = " ".join(pages)
    assert full.count("TỔNG BÁO GIÁ") == 1 and "TỔNG BÁO GIÁ" in pages[-1]
    assert all("HÀNG HÓA / DỊCH VỤ" in page for page in pages)
    assert f"{360000 * count:,}".replace(",", ".") + " đ" in pages[-1]
    assert full.count("Túi chống sốc 14 inch") == count
    positions = [full.index(f"Dòng {i + 1:02}") for i in range(count)]
    assert positions == sorted(positions)
assert "NHÁP" in inspect("draft.pdf")[0]
assert "NHÁP" not in inspect("issued.pdf")[0]

pages = inspect("ten.pdf")
assert len(pages) == 1
text = " ".join(pages[0].split())
lines = json.loads((folder / "lines.json").read_text())
assert len(lines) == 10 and text.count("Cái") == 10
for n, row in enumerate(lines, 1):
    name = row["name"].replace(" | ", " ", 1).replace(" | ", " · ")
    value = f"{row['price']:,}".replace(",", ".") + " đ"
    assert f"{n} {name} {row['warranty']} Cái 1 {value} {value}" in text, (name, text)
assert "107.500.000 đ" in text and "Giảm giá 500.000 đ" in text
assert "TỔNG BÁO GIÁ 107.000.000 đ" in text and "Một trăm lẻ bảy triệu đồng" in text
assert "Khách lẻ" in text and "NGƯỜI LẬP BÁO GIÁ" in text
assert text.count("Ký và ghi rõ họ tên") == 2
assert all(x not in text for x in ("Đã thu", "Còn nợ", "Đã thanh toán", "NHÁP"))
for name in ["large.pdf", "split.pdf"]:
    pages = inspect(name)
    text = " ".join(" ".join(pages).split())
    assert text.count("TỔNG BÁO GIÁ 179.999.500.000 đ") == 1
    assert "NGƯỜI LẬP BÁO GIÁ" in pages[-1]
    if name == "large.pdf":
        assert text.count("Giao theo thỏa thuận.") == 25
        assert text.count("Đặc tính kỹ thuật chi tiết.") == 17
    else:
        assert len(pages) > 1 and text.split().count("A") == 240
