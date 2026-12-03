using PhotoTime.App.ViewModels;

namespace PhotoTime.App.Views;

public partial class HistoryPage : ContentPage
{
    public HistoryPage(HistoryViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await ((HistoryViewModel)BindingContext).LoadAsync();
    }
}
