using System.Runtime.InteropServices;
using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;

namespace PhotoTime.App.Services;

public sealed class AndroidPerformanceMetrics : IDeviceMetricsProvider,IStressStorageInfo
{
    public DeviceProfile Profile { get; } = new(Android.OS.Build.Manufacturer??"unknown",Android.OS.Build.Model??"unknown",
        Android.OS.Build.VERSION.Release??"unknown",(int)Android.OS.Build.VERSION.SdkInt,AppInfo.VersionString,
        RuntimeInformation.FrameworkDescription,
        string.Join("-",new[]{typeof(AndroidPerformanceMetrics).Assembly,typeof(PerformanceMonitor).Assembly,
            typeof(PhotoTime.Core.Performance.RunRecord).Assembly,typeof(PhotoTime.Infrastructure.Performance.PerformanceExport).Assembly}
            .Select(a=>a.ManifestModule.ModuleVersionId.ToString("N"))),
#if DEBUG
        true
#else
        false
#endif
    );
    public MemorySample Sample(double elapsedMs)
    {
        using var info=new Android.OS.Debug.MemoryInfo();Android.OS.Debug.GetMemoryInfo(info);
        return new(elapsedMs,GC.GetTotalMemory(false),(long)info.TotalPss*1024);
    }
    public long AvailableBytes { get {using var stat=new Android.OS.StatFs(FileSystem.AppDataDirectory);return stat.AvailableBytes;} }
    public long BackupUsedBytes
    {
        get {var path=Path.Combine(FileSystem.AppDataDirectory,"backups");return Directory.Exists(path)?Directory.EnumerateFiles(path).Sum(p=>new FileInfo(p).Length):0;}
    }
}
