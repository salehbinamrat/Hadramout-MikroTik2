using Hadramout.Core;
using Xunit;

namespace Hadramout.Core.Tests;

public sealed class WorkspaceNavigationCatalogTests
{
    [Fact]
    public void ContainsAllSeventeenApprovedV11ScreensWithUniqueIdsAndFourGroups()
    {
        Assert.Equal(17, WorkspaceNavigationCatalog.AllPages.Count);
        Assert.Equal(16, WorkspaceNavigationCatalog.SidebarPages.Count);

        for (int i = 0; i <= 16; i++)
        {
            string id = $"UI-{i:00}";
            WorkspacePageDefinition? page = WorkspaceNavigationCatalog.FindByUiId(id);
            Assert.NotNull(page);
            Assert.False(string.IsNullOrWhiteSpace(page.TitleAr));
            Assert.False(string.IsNullOrWhiteSpace(page.SubtitleAr));
        }

        Assert.Equal(17, WorkspaceNavigationCatalog.AllPages.Select(p => p.UiId).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(17, WorkspaceNavigationCatalog.AllPages.Select(p => p.HashSlug).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(4, WorkspaceNavigationCatalog.SidebarPages.Select(p => p.Group).Distinct().Count());
    }
}
