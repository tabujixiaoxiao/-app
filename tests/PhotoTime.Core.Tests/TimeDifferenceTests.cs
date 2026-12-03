using PhotoTime.Core.DateRules;
using PhotoTime.Core.Metadata;
using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Planning;

namespace PhotoTime.Core.Tests;

public class TimeDifferenceTests
{
    private static readonly DateTime Target=new(2026,1,1,12,0,0);
    [Theory]
    [InlineData(0,TimeDifference.WithinOneDay)]
    [InlineData(86400,TimeDifference.WithinOneDay)]
    [InlineData(-86400,TimeDifference.WithinOneDay)]
    [InlineData(86401,TimeDifference.NeedsCorrection)]
    [InlineData(-86401,TimeDifference.NeedsCorrection)]
    public void StrictAbsoluteOneDayThreshold(int seconds,TimeDifference expected)
    {
        var ms=new DateTimeOffset(Target,TimeSpan.FromHours(8)).AddSeconds(seconds).ToUnixTimeMilliseconds();
        var zone=TimeZoneInfo.CreateCustomTimeZone("test+8",TimeSpan.FromHours(8),"test","test");
        Assert.Equal(expected,PhotoTimeDifference.Compare(Target,ms,zone));
    }
    [Fact]
    public void UnknownTimestampsAreNotCalledCorrect()
    {
        Assert.Equal(TimeDifference.Unknown,PhotoTimeDifference.Compare(Target,null,TimeZoneInfo.Utc));
        Assert.Equal(TimeDifference.Unknown,PhotoTimeDifference.Compare(Target,long.MaxValue,TimeZoneInfo.Utc));
    }
    [Fact]
    public async Task CorrectImagesAvoidExpensiveMetadataReads()
    {
        var inspector=new Inspector(false);
        var candidates=Enumerable.Range(0,300).Select(i=>new PhotoReviewCandidate(new(i.ToString(),"image.jpg","",0,null),Target)).ToArray();
        var results=await new PhotoReviewService(inspector).ReviewAsync(candidates,TimeZoneInfo.Utc,null,default);
        Assert.Equal(300,results.Count);
        Assert.All(results,r=>Assert.Equal(TimeDifference.WithinOneDay,r.Difference));
        Assert.Equal(0,inspector.DetailedReads);
        Assert.InRange(inspector.Peak,1,2);
    }
    [Fact]
    public async Task MismatchesAreReadAndFailureIsIsolated()
    {
        var inspector=new Inspector(true);
        var candidates=new[] {"bad","one","two"}.Select(id=>new PhotoReviewCandidate(new(id,"image.jpg","",0,null),Target)).ToArray();
        var results=await new PhotoReviewService(inspector).ReviewAsync(candidates,TimeZoneInfo.Utc,null,default);
        Assert.Equal(TimeDifference.Unknown,results[0].Difference);
        Assert.All(results.Skip(1),r=>Assert.Equal(TimeDifference.NeedsCorrection,r.Difference));
        Assert.Equal(2,inspector.DetailedReads);
    }
    private sealed class Inspector(bool mismatch) : IPhotoInspector
    {
        public int DetailedReads,Peak;
        private int _active;
        private static PhotoMetadata Metadata(long ms)
        {
            var field=new MetadataField(ReadState.Available,"test");
            var ability=new FieldCapability(WriteCapability.RequiresVerification,"test");
            return new(field,field,field,field,field,null,ability,ability,ability,null,ms);
        }
        public Task<PhotoMetadata> InspectAsync(string id,CancellationToken ct)
        {
            Interlocked.Increment(ref DetailedReads);
            return Task.FromResult(Metadata(new DateTimeOffset(Target,TimeSpan.Zero).AddDays(3).ToUnixTimeMilliseconds()));
        }
        public async Task<PhotoMetadata> InspectFileTimeAsync(string id,CancellationToken ct)
        {
            var current=Interlocked.Increment(ref _active);
            int old;
            do {old=Peak;if(current<=old)break;}while(Interlocked.CompareExchange(ref Peak,current,old)!=old);
            try
            {
                await Task.Delay(2,ct);
                if(id=="bad")throw new IOException("permission denied");
                return Metadata(new DateTimeOffset(Target,TimeSpan.Zero).AddDays(mismatch?3:0).ToUnixTimeMilliseconds());
            }
            finally{Interlocked.Decrement(ref _active);}
        }
    }
}
