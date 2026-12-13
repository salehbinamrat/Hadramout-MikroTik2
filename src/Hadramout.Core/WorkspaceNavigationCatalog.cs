namespace Hadramout.Core;

public enum WorkspaceNavGroup
{
    CommandAndNetwork = 0,
    RouterServices = 1,
    PlansCardsAndPrint = 2,
    CommerceMonitorAndSystem = 3
}

public enum PageLayoutPattern
{
    SplitAuthenticationCard = 0,
    DashboardKpiAndCharts = 1,
    MasterDetailSplit = 2,
    ServiceWorkspaceWithKpis = 3,
    CatalogGridAndInspector = 4,
    DesignerAndLivePreview = 5,
    TwoColumnSettingsAndActions = 6
}

public sealed record WorkspacePageDefinition(
    string UiId,
    string HashSlug,
    string TitleAr,
    string SubtitleAr,
    WorkspaceNavGroup Group,
    string GroupTitleAr,
    PageLayoutPattern Layout,
    AppPermission RequiredPermission,
    bool ShowInSidebar,
    bool HasKpiStrip);

/// <summary>
/// Authoritative v1.1 catalog of all 17 approved screens (UI-00..UI-16) and their
/// RTL navigation grouping, layout architecture, and RBAC permission gates.
/// </summary>
public static class WorkspaceNavigationCatalog
{
    public static IReadOnlyList<WorkspacePageDefinition> AllPages { get; } =
    [
        new("UI-00", "login", "تسجيل الدخول", "اتصال آمن بالراوتر عبر API / API-SSL",
            WorkspaceNavGroup.CommandAndNetwork, "القيادة والشبكة",
            PageLayoutPattern.SplitAuthenticationCard, AppPermission.None, ShowInSidebar: false, HasKpiStrip: false),

        new("UI-01", "home", "الرئيسية", "ملخص الشبكة والراوترات والبيانات المحلية",
            WorkspaceNavGroup.CommandAndNetwork, "القيادة والشبكة",
            PageLayoutPattern.DashboardKpiAndCharts, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-02", "networks", "الشبكات والاتصالات", "إدارة المواقع والراوترات المحفوظة وسياسة الاتصال",
            WorkspaceNavGroup.CommandAndNetwork, "القيادة والشبكة",
            PageLayoutPattern.MasterDetailSplit, AppPermission.ManageRouters, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-03", "services", "خدمات الراوتر", "فحص حزم RouterOS وخدمات الشبكة المتاحة",
            WorkspaceNavGroup.RouterServices, "خدمات الراوتر",
            PageLayoutPattern.MasterDetailSplit, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-04", "hotspot", "Hotspot", "إدارة مستخدمي وملفات Hotspot والجلسات النشطة",
            WorkspaceNavGroup.RouterServices, "خدمات الراوتر",
            PageLayoutPattern.ServiceWorkspaceWithKpis, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-05", "um6", "User Manager v6", "إدارة مستخدمي وباقات User Manager v6",
            WorkspaceNavGroup.RouterServices, "خدمات الراوتر",
            PageLayoutPattern.ServiceWorkspaceWithKpis, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-06", "um7", "User Manager v7", "إدارة مستخدمي وقيود User Manager v7",
            WorkspaceNavGroup.RouterServices, "خدمات الراوتر",
            PageLayoutPattern.ServiceWorkspaceWithKpis, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-07", "pppoe", "PPPoE", "إدارة حسابات PPPoE والملفات والجلسات",
            WorkspaceNavGroup.RouterServices, "خدمات الراوتر",
            PageLayoutPattern.ServiceWorkspaceWithKpis, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-08", "plans", "الباقات", "تصميم وإدارة الباقات الموحدة عبر الخدمات",
            WorkspaceNavGroup.PlansCardsAndPrint, "الباقات والكروت والطباعة",
            PageLayoutPattern.CatalogGridAndInspector, AppPermission.CreateVouchers, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-09", "cards", "الكروت والدفعات", "إنشاء الدفعات المجزأة وحجز وتأكيد واستئناف الكروت",
            WorkspaceNavGroup.PlansCardsAndPrint, "الباقات والكروت والطباعة",
            PageLayoutPattern.CatalogGridAndInspector, AppPermission.CreateVouchers, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-10", "sessions", "الجلسات والمتصلون", "مراقبة الجلسات النشطة والاستهلاك المباشر",
            WorkspaceNavGroup.PlansCardsAndPrint, "الباقات والكروت والطباعة",
            PageLayoutPattern.ServiceWorkspaceWithKpis, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-11", "print", "التصميم والطباعة", "مصمم قوالب الكروت ورموز QR والطباعة الآمنة",
            WorkspaceNavGroup.PlansCardsAndPrint, "الباقات والكروت والطباعة",
            PageLayoutPattern.DesignerAndLivePreview, AppPermission.PrintVouchers, ShowInSidebar: true, HasKpiStrip: false),

        new("UI-12", "sales", "المبيعات والمحاسبة", "نقطة البيع والموزعون والصندوق وسجل القيود الثابت",
            WorkspaceNavGroup.CommerceMonitorAndSystem, "التجارة والمراقبة والنظام",
            PageLayoutPattern.DashboardKpiAndCharts, AppPermission.ManageSales, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-13", "reports", "التقارير", "التقارير الفنية والمالية وتصدير الكشوفات",
            WorkspaceNavGroup.CommerceMonitorAndSystem, "التجارة والمراقبة والنظام",
            PageLayoutPattern.MasterDetailSplit, AppPermission.ExportData, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-14", "monitor", "مراقبة الشبكات", "المراقبة المتعددة للراوترات والموارد والتنبيهات",
            WorkspaceNavGroup.CommerceMonitorAndSystem, "التجارة والمراقبة والنظام",
            PageLayoutPattern.DashboardKpiAndCharts, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true),

        new("UI-15", "settings", "الإعدادات", "النسخ الاحتياطي والمشغلون والصلاحيات والمظهر",
            WorkspaceNavGroup.CommerceMonitorAndSystem, "التجارة والمراقبة والنظام",
            PageLayoutPattern.TwoColumnSettingsAndActions, AppPermission.ManageSystemSettings, ShowInSidebar: true, HasKpiStrip: false),

        new("UI-16", "diagnostics", "التشخيص", "فحوصات الاتصال وقاعدة البيانات وسجل التدقيق",
            WorkspaceNavGroup.CommerceMonitorAndSystem, "التجارة والمراقبة والنظام",
            PageLayoutPattern.MasterDetailSplit, AppPermission.None, ShowInSidebar: true, HasKpiStrip: true)
    ];

    public static IReadOnlyList<WorkspacePageDefinition> SidebarPages { get; } =
        AllPages.Where(p => p.ShowInSidebar).ToArray();

    public static WorkspacePageDefinition? FindByUiId(string uiId)
    {
        if (string.IsNullOrWhiteSpace(uiId))
        {
            return null;
        }

        return AllPages.FirstOrDefault(p => string.Equals(p.UiId, uiId.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}
