from pathlib import Path
from datetime import datetime
from zipfile import ZipFile
import openpyxl

root = Path("artifacts/excel/files")
for name, counts in {"trade":{"Thu hàng":16,"Hàng thu":16,"Thực chi":2},
                     "both":{"Bán hàng":6847,"Sửa chữa":1571,"Máy":2,"Dịch vụ":3},
                     "products":{"Sản phẩm":2109},"stock":{"Sản phẩm":433}}.items():
    path=root/(name+".xlsx")
    with ZipFile(path) as archive:
        assert not archive.testzip()
        assert not any('external' in n.lower() for n in archive.namelist())
    doc=openpyxl.load_workbook(path)
    for sheet in doc:
        assert sheet.freeze_panes=='A2' and sheet.auto_filter.ref
        for row in sheet:
            assert all(cell.data_type!='f' and not cell.hyperlink for cell in row)
    for title,count in counts.items():
        rows=list(doc[title].values)[1:]
        assert len(rows)==len(set(r[-1] for r in rows))==count
        print(name,title,count)
    if name=="trade":
        receipts=list(doc["Thu hàng"].values)[1:]
        assert sum(r[6] for r in receipts if r[4]=="Đã hoàn tất")==78090000
        assert sorted(r[3] for r in list(doc["Thực chi"].values)[1:])==[500000,1500000]
        assert all(isinstance(r[1],datetime) and r[3].startswith("0") for r in receipts)
    if name=="both":
        repair=next(r for r in doc["Sửa chữa"].values if r[4]==2)
        assert repair[9:13]==(1000000,300000,300000,700000)
        assert sum(r[4] for r in list(doc["Dịch vụ"].values)[1:])==1000000
    if name=="products":
        assert set(["=1+1","+1","-9","@SUM","\t=2","\n+3"]) <= set(r[2] for r in rows)
        assert all(isinstance(r[0],str) and isinstance(r[11],datetime) for r in rows)
    if name=="stock":
        assert all(r[8]=="InStock" for r in rows)
print("PASS")

if (root/'paid.xlsx').exists():
    paid=openpyxl.load_workbook(root/'paid.xlsx')
    assert list(paid['Sửa chữa'].values)[1][11:13]==(1000000,0)
    assert sorted(r[4] for r in list(paid['Giao dịch'].values)[1:])==[200000,300000,500000]
    assert 'Giá vốn' not in openpyxl.load_workbook(root/'limited.xlsx').sheetnames
    print('PASS two sources, zero debt, no cost for sales role')
