namespace PhotoTime.App.Services;

public static class AppDiagnostics
{
    private static readonly object Gate=new();
    private static string? _folder;
    public static void Initialize()
    {
        _folder=Path.Combine(FileSystem.AppDataDirectory,"diagnostics");
        try { Directory.CreateDirectory(_folder); } catch { _folder=null; }
        AppDomain.CurrentDomain.UnhandledException+=(_,e)=>Write("unhandled",e.ExceptionObject.ToString()??"unknown");
        TaskScheduler.UnobservedTaskException+=(_,e)=>Write("unobserved",e.Exception.ToString());
        Android.Runtime.AndroidEnvironment.UnhandledExceptionRaiser+=(_,e)=>Write("android-unhandled",e.Exception.ToString());
        Write("startup",$"version={AppInfo.VersionString}, sdk={Android.OS.Build.VERSION.SdkInt}, runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}, corelib={typeof(Task).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute),false).OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion}");
    }
    public static void Write(string phase,string detail)
    {
        try
        {
            lock(Gate)
            {
                if(_folder is null)return;
                var path=Path.Combine(_folder,"current.log");
                if(File.Exists(path)&&new FileInfo(path).Length>1024*1024)
                    File.Move(path,Path.Combine(_folder,"previous.log"),true);
                File.AppendAllText(path,$"{DateTimeOffset.Now:O} [{phase}] {detail}{Environment.NewLine}");
            }
        }
        catch { /* Diagnostic storage failure must not crash a photo operation. */ }
    }
    public static void Sample(string phase,string detail)
    {
        try
        {
            using var info=new Android.OS.Debug.MemoryInfo();
            Android.OS.Debug.GetMemoryInfo(info);
            Write(phase,$"{detail}; managed={GC.GetTotalMemory(false)}; pssKB={info.TotalPss}; fd={Directory.EnumerateFiles("/proc/self/fd").Count()}; threads={Directory.EnumerateDirectories("/proc/self/task").Count()}; pool={ThreadPool.ThreadCount}");
        }
        catch { Write(phase,detail); }
    }
    public static string Export()
    {
        var path=Path.Combine(FileSystem.CacheDirectory,"PhotoTime-diagnostics.txt");
        lock(Gate)
        {
            var parts=_folder is null ? Array.Empty<string>() : new[] {"previous.log","current.log"}
                .Select(n=>Path.Combine(_folder,n)).Where(File.Exists).Select(File.ReadAllText).ToArray();
            File.WriteAllText(path,string.Join(Environment.NewLine,parts));
        }
        return path;
    }
}
