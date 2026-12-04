using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.DateRules;
using PhotoTime.Core.Metadata;

namespace PhotoTime.Application.Planning;

public sealed record PhotoReviewCandidate(PhotoFile File, DateTime Target);
public sealed record PhotoReviewResult(string Id,TimeDifference Difference,PhotoMetadata? Metadata,string? Error);

public sealed class PhotoReviewService(IPhotoInspector inspector)
{
    public async Task<IReadOnlyList<PhotoReviewResult>> ReviewAsync(IReadOnlyList<PhotoReviewCandidate> candidates,
        TimeZoneInfo zone,IProgress<int>? progress,CancellationToken ct)
    {
        var results=new PhotoReviewResult[candidates.Count];
        var completed=0;
        var next = -1;
        async Task ReadWorker()
        {
          while (true)
          {
            ct.ThrowIfCancellationRequested();
            var index = Interlocked.Increment(ref next);
            if (index >= candidates.Count) return;
            var token = ct;
            var candidate=candidates[index];
            using var item=PerformanceContext.ForItem(index+1);
            var started=System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                var cheap=await inspector.InspectFileTimeAsync(candidate.File.Id,token);
                var difference=PhotoTimeDifference.Compare(candidate.Target,cheap.FileModifiedMilliseconds,zone);
                PhotoMetadata? details=null;
                if(difference==TimeDifference.NeedsCorrection)
                {
                    details=await inspector.InspectAsync(candidate.File.Id,token);
                    difference=PhotoTimeDifference.Compare(candidate.Target,details.FileModifiedMilliseconds,zone);
                }
                results[index]=new(candidate.File.Id,difference,details,
                    difference==TimeDifference.Unknown ? "文件修改时间不可用或目标时区存在歧义" : null);
            }
            catch(Exception) when(token.IsCancellationRequested)
            {
                PerformanceContext.Current?.Item(index+1,System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,ItemOutcome.Cancelled);
                throw new OperationCanceledException(token);
            }
            catch(Exception error) { PerformanceContext.Exception(error);results[index]=new(candidate.File.Id,TimeDifference.Unknown,null,error.Message); }
            PerformanceContext.Current?.Item(index+1,System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                results[index].Difference==TimeDifference.Unknown||results[index].Metadata?.ExifOriginal.State==ReadState.Unavailable?ItemOutcome.Failed:ItemOutcome.Success);
            var done=Interlocked.Increment(ref completed);
            if(done%10==0||done==candidates.Count)progress?.Report(done);
          }
        }
        await Task.WhenAll(Threading.PhotoWorkQueue.Run(ReadWorker, ct), Threading.PhotoWorkQueue.Run(ReadWorker, ct));
        return results;
    }
}
