using PhotoTime.App.Views;

namespace PhotoTime.App;

public partial class AppShell : Shell
{
    public AppShell(HomePage home, HistoryPage history, SettingsPage settings, LibraryPage library)
    {
        InitializeComponent();
        var tabs = new TabBar();
        tabs.Items.Add(CreateTab("首页", "home", home));
        tabs.Items.Add(CreateTab("图片", "library", library));
        tabs.Items.Add(CreateTab("操作记录", "history", history));
        tabs.Items.Add(CreateTab("设置", "settings", settings));
        Items.Add(tabs);
    }

    private static Tab CreateTab(string title, string route, ContentPage page)
    {
        var tab = new Tab { Title = title, Route = route };
        tab.Items.Add(new ShellContent { Title = title, Route = route + "-page", Content = page });
        return tab;
    }
}
