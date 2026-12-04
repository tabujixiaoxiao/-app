using PhotoTime.App.ViewModels;
namespace PhotoTime.App.Views;
public partial class DeveloperPage:ContentPage
{
    public DeveloperPage(DeveloperViewModel vm)
    {
        InitializeComponent();BindingContext=vm;
        vm.ShowDetailRequested+=async ()=>
        {try{await Navigation.PushAsync(new PerformanceReportPage(vm));}catch{await DisplayAlertAsync("性能报告","打开失败，请重新查看报告。","确定");}};
    }
    protected override async void OnAppearing(){base.OnAppearing();try{await ((DeveloperViewModel)BindingContext).LoadAsync();}catch{await DisplayAlertAsync("性能报告","读取失败，图片处理功能不受影响。","确定");}}
}
