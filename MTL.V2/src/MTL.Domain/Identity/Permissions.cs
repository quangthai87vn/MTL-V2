namespace MTL.Domain.Identity;

public static class Permissions
{
    public const string DashboardRead = "dashboard.read";
    public const string EmployeesRead = "employees.read";
    public const string EmployeesManage = "employees.manage";
    public const string RolesManage = "roles.manage";
    public const string ProductsRead = "products.read";
    public const string ProductsManage = "products.manage";
    public const string WooCommerceManage = "woocommerce.manage";
    public const string QuotesRead = "quotes.read";
    public const string QuotesManage = "quotes.manage";
    public const string QuotesConvert = "quotes.convert";
    public const string QuotesPrice = "quotes.price";
    public const string SalesRead = "sales.read";
    public const string SalesManage = "sales.manage";
    public const string SalesConfirm = "sales.orders.confirm";
    public const string SalesReserve = "sales.inventory.reserve";
    public const string SalesDeliver = "sales.orders.deliver";
    public const string SalesDeliverWithDebt = "sales.orders.deliver_with_debt";
    public const string SalesCancel = "sales.orders.cancel";
    public const string RepairDiagnose = "repair.orders.diagnose";
    public const string RepairQuote = "repair.orders.quote";
    public const string RepairApprove = "repair.orders.approve";
    public const string RepairComplete = "repair.orders.complete";
    public const string RepairDeliver = "repair.orders.deliver";
    public const string RepairDeliverWithDebt = "repair.orders.deliver_with_debt";
    public const string RepairCancel = "repair.orders.cancel";
    public const string TradeInsRead = "tradeins.read";
    public const string TradeInsManage = "tradeins.manage";
    public const string PurchasesRead = "purchases.read";
    public const string PurchasesManage = "purchases.manage";
    public const string CustomersRead = "customers.read";
    public const string CustomersManage = "customers.manage";
    public const string InventoryRead = "inventory.read";
    public const string InventoryManage = "inventory.manage";
    public const string MarketingRead = "marketing.read";
    public const string MarketingManage = "marketing.manage";
    public const string ReportsRead = "reports.read";
    public const string FinanceRead = "finance.read";
    public const string PaymentsPost = "finance.payments.post";
    public const string PaymentsBackdate = "finance.payments.backdate";
    public const string PaymentsRefund = "finance.payments.refund";
    public const string PaymentsReverse = "finance.payments.reverse";
    public const string TransfersManage = "finance.transfers.manage";
    public const string FinancialPeriodsClose = "finance.periods.close";
    public const string FinancialPeriodsReopen = "finance.periods.reopen";
    public const string FinancialAdjustmentsApprove = "finance.adjustments.approve";
    public const string FinancialCutoverManage = "finance.cutover.manage";
    public const string SettingsManage = "settings.manage";
    public const string AuditRead = "audit.read";

    public static readonly IReadOnlyList<string> All =
    [
        DashboardRead,
        EmployeesRead,
        EmployeesManage,
        RolesManage,
        ProductsRead,
        ProductsManage,
        WooCommerceManage,
        QuotesRead,
        QuotesManage,
        QuotesConvert,
        QuotesPrice,
        SalesRead,
        SalesManage,
        SalesConfirm,
        SalesReserve,
        SalesDeliver,
        SalesDeliverWithDebt,
        SalesCancel,
        RepairDiagnose,
        RepairQuote,
        RepairApprove,
        RepairComplete,
        RepairDeliver,
        RepairDeliverWithDebt,
        RepairCancel,
        TradeInsRead,
        TradeInsManage,
        PurchasesRead,
        PurchasesManage,
        CustomersRead,
        CustomersManage,
        InventoryRead,
        InventoryManage,
        MarketingRead, MarketingManage,
        ReportsRead,
        FinanceRead,
        PaymentsPost,
        PaymentsBackdate,
        PaymentsRefund,
        PaymentsReverse,
        TransfersManage,
        FinancialPeriodsClose,
        FinancialPeriodsReopen,
        FinancialAdjustmentsApprove,
        FinancialCutoverManage,
        SettingsManage,
        AuditRead
    ];
}

public static class SystemRoles
{
    public const string Administrator = "Administrator";
    public const string Manager = "Manager";
    public const string Sales = "Sales";
    public const string Warehouse = "Warehouse";
}

