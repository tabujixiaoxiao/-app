using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace PhotoTime.App;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
#if DEBUG
        if (Intent?.GetBooleanExtra("phototime_selftest", false) == true)
            _ = PhotoTime.App.Platforms.Android.AndroidSampleValidator.RunAsync();
        if(Intent?.GetBooleanExtra("phototime_perf_selftest",false)==true)
        {
            Intent.RemoveExtra("phototime_perf_selftest");
            // A restored Android activity must not replay a previous test request.
            if(savedInstanceState is null)_=PhotoTime.App.Platforms.Android.PerformanceDeviceValidator.RunAsync();
        }
#endif
    }
#if DEBUG
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if(intent?.GetBooleanExtra("phototime_perf_cancel",false)==true)PhotoTime.App.Platforms.Android.PerformanceDeviceValidator.Cancel();
        if(intent?.GetBooleanExtra("phototime_perf_selftest",false)==true)
        {
            intent.RemoveExtra("phototime_perf_selftest");
            _=PhotoTime.App.Platforms.Android.PerformanceDeviceValidator.RunAsync();
        }
    }
#endif
    private const int FolderRequest = 7312;
    private TaskCompletionSource<Intent?>? _folderRequest;

    public Task<Intent?> SelectFolderAsync()
    {
        if (_folderRequest is not null) throw new InvalidOperationException("文件夹选择器已打开。");
        _folderRequest = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var task = _folderRequest.Task;
        try
        {
            var intent = new Intent(Intent.ActionOpenDocumentTree);
            intent.AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantWriteUriPermission |
                            ActivityFlags.GrantPersistableUriPermission | ActivityFlags.GrantPrefixUriPermission);
            StartActivityForResult(intent, FolderRequest);
        }
        catch (Exception error)
        {
            _folderRequest.TrySetException(error);
            _folderRequest = null;
        }
        return task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != FolderRequest) return;
        var request = _folderRequest;
        _folderRequest = null;
        request?.TrySetResult(resultCode == Result.Ok ? data : null);
    }

    protected override void OnDestroy()
    {
        _folderRequest?.TrySetCanceled();
        _folderRequest = null;
        base.OnDestroy();
    }
}
