using PhotoTime.App.ViewModels;
namespace PhotoTime.App.Views;
public partial class PerformanceReportPage:ContentPage
{
    public PerformanceReportPage(DeveloperViewModel vm){InitializeComponent();BindingContext=vm;}
}
