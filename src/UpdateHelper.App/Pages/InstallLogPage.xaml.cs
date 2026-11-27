namespace UpdateHelper.App.Pages;

public partial class InstallLogPage : System.Windows.Controls.Page
{
    public InstallLogPage()
    {
        DataContext = AppHost.MonitorInstall;
        InitializeComponent();
        Loaded += (_, _) => AppHost.MonitorInstall.LoadLatest();
    }
}
