using Hadramout.Core;

namespace Hadramout.Desktop.Mvvm;

public sealed record ActiveRouterScope(
    Guid SiteId,
    string SiteName,
    Guid RouterId,
    string RouterName,
    BackendKind ServiceKind);

/// <summary>
/// Manages approved UI-00..UI-16 navigation state, active router isolation scope, and theme preference.
/// </summary>
public sealed class WorkspaceShellViewModel : ObservableObject
{
    public static readonly IReadOnlyList<string> ApprovedPageIds =
    [
        "UI-00", "UI-01", "UI-02", "UI-03", "UI-04", "UI-05", "UI-06", "UI-07", "UI-08",
        "UI-09", "UI-10", "UI-11", "UI-12", "UI-13", "UI-14", "UI-15", "UI-16"
    ];

    private string currentPageId = "UI-00";
    private bool isSidebarCollapsed;
    private bool isDarkTheme;
    private ActiveRouterScope? activeScope;
    private UserRole currentRole = UserRole.ReadOnly;
    private string statusMessage = "جاهز — لم يتم الاتصال بعد.";

    public string CurrentPageId
    {
        get => currentPageId;
        private set => SetProperty(ref currentPageId, value);
    }

    public bool IsSidebarCollapsed
    {
        get => isSidebarCollapsed;
        set => SetProperty(ref isSidebarCollapsed, value);
    }

    public bool IsDarkTheme
    {
        get => isDarkTheme;
        set
        {
            if (SetProperty(ref isDarkTheme, value))
            {
                OnPropertyChanged(nameof(ActiveThemeResourcePath));
            }
        }
    }

    public string ActiveThemeResourcePath =>
        IsDarkTheme ? "Themes/GlossyDark.xaml" : "Themes/GlossyBlue.xaml";

    public ActiveRouterScope? ActiveScope
    {
        get => activeScope;
        set => SetProperty(ref activeScope, value);
    }

    public UserRole CurrentRole
    {
        get => currentRole;
        set => SetProperty(ref currentRole, value);
    }

    public string StatusMessage
    {
        get => statusMessage;
        set => SetProperty(ref statusMessage, value);
    }

    public bool NavigateTo(string pageId)
    {
        if (string.IsNullOrWhiteSpace(pageId) ||
            !ApprovedPageIds.Contains(pageId, StringComparer.Ordinal))
        {
            return false;
        }

        CurrentPageId = pageId;
        return true;
    }

    public bool IsScopeMatching(Guid expectedRouterId, BackendKind expectedService) =>
        ActiveScope is { } current &&
        current.RouterId == expectedRouterId &&
        current.ServiceKind == expectedService;
}
