"""Read only the disposable workbooks created by quotes.cjs."""
import os
from datetime import datetime
from pathlib import Path
from openpyxl import load_workbook

root = Path(os.environ["QUOTE_TEST_OUTPUT"])
book = load_workbook(root / "quotes-filtered.xlsx")
summary, detail = book["Tổng hợp báo giá"], book["Chi tiết báo giá"]
assert summary.max_row == 28 and detail.max_row == 55
assert len({r[0].value for r in list(summary.rows)[1:]}) == 27
for row in list(summary.rows)[1:]:
    assert row[3].value == "Nguyễn Hoàng" and row[5].value.startswith("Công ty Điện máy")
    assert row[4].value == "0900123456" and row[4].data_type == "s"
    assert isinstance(row[2].value, datetime) and row[7].number_format == "dd/mm/yyyy"
    assert [x.value for x in row[8:11]] == [900000, 60000, 840000]
    assert row[10].number_format == "#,##0"
assert detail["B3"].value == "=SUM(A1)" and detail["B3"].data_type == "s"
assert detail["J2"].value == 750000
assert sum(cell.value for cell in summary["K"][1:]) == 840000 * 27
selected = load_workbook(root / "quotes-selected.xlsx")
assert selected.worksheets[0].max_row == 3 and "Chi tiết báo giá" not in selected.sheetnames
assert load_workbook(root / "quotes-all.xlsx").worksheets[0].max_row >= 28
print("PASS XLSX values, date/money formats, leading zero, formula safety, line totals and summary")
