\set ON_ERROR_STOP on
begin;
do $$begin
if current_database() <> 'quotes_web_test' or inet_server_port() <> 55832 or (select count(*) from "SalesInvoices")<>1
then raise exception 'Requires disposable three-forms fixture'; end if; end$$;
insert into "Products" select (jsonb_populate_record(null::"Products",to_jsonb(x)||jsonb_build_object(
'Id',gen_random_uuid(),'Sku',lpad(i::text,7,'0'),'Name',case when i<7 then (array['=1+1','+1','-9','@SUM',E'\t=2',E'\n+3'])[i] else 'Laptop thử nghiệm '||i end,
'Slug',null,'Availability',case when i<=430 then 'InStock' else 'OutOfStock' end,'StockQuantity',case when i<=430 then 1 else 0 end))).*
from (select * from "Products" limit 1) x,generate_series(1,2106) i;
insert into "SalesInvoices" select (jsonb_populate_record(null::"SalesInvoices",to_jsonb(x)||jsonb_build_object(
'Id',gen_random_uuid(),'Number','QA-'||i,'CustomerName','Khách thử '||i,'CustomerPhone','0900000012',
'Type',case when i<=6847 then 'Sale' else 'Repair' end,'Status','Draft','SalesOrderStatus',case when i<=6847 then 'Draft' end,
'RepairStatus',case when i>6847 then 'Received' end,'PaidAmount',0,'TotalAmount',0,'Subtotal',0))).*
from "SalesInvoices" x,generate_series(1,8417) i;
insert into "TradeInReceipts" select (jsonb_populate_record(null::"TradeInReceipts",to_jsonb(x)||jsonb_build_object(
'Id',gen_random_uuid(),'Number','TH-QA-'||i,'SellerName','Nguyễn Minh '||i,'SellerPhone','0900000000',
'Status',case when i<=13 then 'Completed' else 'InProgress' end,'TotalAmount',case when i=13 then 4090000 else 6000000 end))).*
from "TradeInReceipts" x,generate_series(1,15) i;
insert into "TradeInReceiptLines" select (jsonb_populate_record(null::"TradeInReceiptLines",to_jsonb(l)||jsonb_build_object(
'Id',gen_random_uuid(),'TradeInReceiptId',x."Id",'ProductName','Laptop Dell Latitude 5420 · i5 · 16 GB · 512 GB','Quantity',1,'UnitPrice',x."TotalAmount",'LineTotal',x."TotalAmount"))).*
from "TradeInReceipts" x,(select * from "TradeInReceiptLines" limit 1) l where x."Number" like 'TH-QA-%';
select "Amount" from "RepairOrderServiceTypes";
select "Status",count(*),sum("TotalAmount") from "TradeInReceipts" group by 1;
commit;
