select count(*),sum("TotalAmount"),sum("PaidAmount") from "SalesInvoices";
select "Type",count(*) from "SalesInvoices" group by 1 order by 1;
select count(*) from "Products";
select count(*) from "RepairOrders";
select count(*),sum("TotalAmount") from "TradeInReceipts" where "Status"='Completed';
select count(*),sum("Amount") from "PaymentTradeInAllocations";
select count(*),sum("Amount") from "PaymentSalesAllocations";
select count("CitizenIdFrontImageDataUrl"),count("CitizenIdBackImageDataUrl") from "TradeInReceipts";
