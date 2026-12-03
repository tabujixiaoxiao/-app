using Microsoft.Extensions.Logging;
using PhotoTime.App.ViewModels;
using PhotoTime.App.Views;

namespace PhotoTime.App;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder.UseMauiApp<App>().ConfigureFonts(fonts =>
        {
            fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular");
            fonts.AddFont("OpenSans-Semibold.ttf", "OpenSansSemibold");
        });
        builder.Services.AddSingleton<PhotoTime.Core.DateRules.FilenameDateParser>();
        builder.Services.AddSingleton<PhotoTime.Application.Abstractions.IMetadataFileEditor, PhotoTime.App.Platforms.Android.AndroidMetadataFileEditor>();
        builder.Services.AddSingleton<PhotoTime.Application.Abstractions.IOperationRepository>(_ =>
            new PhotoTime.Infrastructure.Persistence.SqliteOperationRepository(Path.Combine(FileSystem.AppDataDirectory, "phototime.db")));
        builder.Services.AddSingleton<PhotoTime.Application.Abstractions.IBackupStore>(_ =>
            new PhotoTime.Infrastructure.Backups.LocalBackupStore(Path.Combine(FileSystem.AppDataDirectory, "backups"),
                () => { using var stats = new Android.OS.StatFs(FileSystem.AppDataDirectory); return stats.AvailableBytes; }));
        builder.Services.AddSingleton<PhotoTime.Application.Processing.PhotoBackupService>();
        builder.Services.AddSingleton<PhotoTime.Application.Abstractions.IPhotoSource, PhotoTime.App.Platforms.Android.AndroidPhotoSource>();
        builder.Services.AddSingleton<LibraryViewModel>();
        builder.Services.AddSingleton<PhotoTime.Application.Abstractions.IPhotoInspector, PhotoTime.App.Platforms.Android.AndroidPhotoInspector>();
        builder.Services.AddSingleton<LibraryPage>();
        builder.Services.AddSingleton<HomeViewModel>();
        builder.Services.AddSingleton<HistoryViewModel>();
        builder.Services.AddSingleton<SettingsViewModel>();
        builder.Services.AddSingleton<HomePage>();
        builder.Services.AddSingleton<HistoryPage>();
        builder.Services.AddSingleton<SettingsPage>();
        builder.Services.AddSingleton<AppShell>();
#if DEBUG
        builder.Logging.AddDebug();
#endif
        return builder.Build();
    }
}
