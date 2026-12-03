using PhotoTime.App.ViewModels;

namespace PhotoTime.App.Views;

public partial class SettingsPage : ContentPage
{
    public SettingsPage(SettingsViewModel viewModel)
    {
        InitializeComponent();
        BindingContext = viewModel;
    }
    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await ((SettingsViewModel)BindingContext).LoadAsync();
    }
}
