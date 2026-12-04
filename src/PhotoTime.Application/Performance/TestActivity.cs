namespace PhotoTime.Application.Performance;

// Only coordinates the new test tools against existing UI operations; no processing policy changes.
public sealed class TestActivity
{
    private readonly object _gate=new();private int _regular;private bool _testing;
    public IDisposable? Enter(bool testing=false)
    {
        lock(_gate)
        {
            if(_testing||testing&&_regular>0)return null;
            if(testing)_testing=true;else _regular++;
            return new PerformanceContext.Lease(()=>{lock(_gate){if(testing)_testing=false;else _regular--;}});
        }
    }
}
