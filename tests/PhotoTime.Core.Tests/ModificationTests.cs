using PhotoTime.Application.Abstractions;
using PhotoTime.Application.Processing;
using PhotoTime.Core.History;
using PhotoTime.Core.Metadata;
using PhotoTime.Infrastructure.Backups;
using PhotoTime.Infrastructure.Persistence;

namespace PhotoTime.Core.Tests;

public sealed class ModificationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(),"PhotoTimeMutation",Guid.NewGuid().ToString("N"));
    private readonly MemoryPhoto _photo = new();
    private readonly DateTimeOffset _target = new(2026,6,12,14,30,25,TimeSpan.FromHours(8));
    private SqliteOperationRepository Repo => new(Path.Combine(_root,"history.db"));
    private LocalBackupStore Backups => new(Path.Combine(_root,"backups"));
    private PhotoFile File => new("photo","IMG_20260612_143025.jpg","",_photo.Bytes.Length,null);
    private PhotoModificationService Service(Action? edited = null, IOperationRepository? repository = null)
    {
        var repo=repository??Repo;
        return new(_photo,new Editor(edited),_photo,Backups,repo,
            new PhotoBackupService(_photo,_photo,Backups,repo),Path.Combine(_root,"staging"));
    }

    [Fact]
    public async Task ModifyAndUndoVerifyBytesAndOriginalTime()
    {
        var original=_photo.Bytes.ToArray();
        var oldTime=_photo.Modified;
        var service=Service();
        var operation=await service.ChangeAsync(File,_target,default);
        Assert.Equal(OperationState.Partial,operation.State);
        Assert.Contains(operation.Fields!, f=>f.Name=="文件创建时间"&&f.Status==FieldStatus.Unsupported);
        Assert.Contains(operation.Fields!, f=>f.Name=="EXIF 拍摄时间"&&f.Status==FieldStatus.Verified);
        Assert.NotEqual(original,_photo.Bytes);
        Assert.Equal(_target.ToUnixTimeMilliseconds(),_photo.Modified);
        var restored=await service.UndoAsync(operation.Id,default);
        Assert.Equal(OperationState.Restored,restored.State);
        Assert.Equal(original,_photo.Bytes);
        Assert.Equal(oldTime,_photo.Modified);
    }

    [Fact]
    public async Task PartialWriteFailureRestoresBackup()
    {
        var original=_photo.Bytes.ToArray();
        _photo.FailNextWrite=true;
        var operation=await Service().ChangeAsync(File,_target,default);
        Assert.Equal(OperationState.RolledBack,operation.State);
        Assert.Equal(original,_photo.Bytes);
        Assert.Equal(2,_photo.Writes);
    }

    [Fact]
    public async Task SourceChangeDuringStagingPreventsCommit()
    {
        var operation=await Service(()=>_photo.Bytes[0]=1).ChangeAsync(File,_target,default);
        Assert.Equal(OperationState.Conflict,operation.State);
        Assert.Equal(0,_photo.Writes);
        Assert.Equal(1,_photo.Bytes[0]);
    }

    [Fact]
    public async Task UndoRejectsExternalChanges()
    {
        var service=Service();
        var operation=await service.ChangeAsync(File,_target,default);
        _photo.Bytes[0]=1;
        var result=await service.UndoAsync(operation.Id,default);
        Assert.Equal(OperationState.Conflict,result.State);
        Assert.Equal(1,_photo.Writes);
        Assert.Equal(1,_photo.Bytes[0]);
    }

    [Fact]
    public async Task DamagedBackupPreventsUndoWrite()
    {
        var service=Service();
        var operation=await service.ChangeAsync(File,_target,default);
        var changed=_photo.Bytes.ToArray();
        await System.IO.File.WriteAllBytesAsync(Path.Combine(_root,"backups",operation.Backup!.Key+".bin"),new byte[2]);
        var result=await service.UndoAsync(operation.Id,default);
        Assert.Equal(OperationState.Partial,result.State);
        Assert.Contains("撤销未执行",result.Message);
        Assert.Equal(changed,_photo.Bytes);
        Assert.Equal(1,_photo.Writes);
    }

    [Fact]
    public async Task CancellationBeforeCommitDoesNotWrite()
    {
        using var ct=new CancellationTokenSource();
        var result=await Service(ct.Cancel).ChangeAsync(File,_target,ct.Token);
        Assert.Equal(OperationState.Cancelled,result.State);
        Assert.Equal(0,_photo.Writes);
    }

    [Fact]
    public async Task FailedUndoRestoresModifiedBytes()
    {
        var service=Service();
        var operation=await service.ChangeAsync(File,_target,default);
        var modified=_photo.Bytes.ToArray();
        _photo.FailNextWrite=true;
        var result=await service.UndoAsync(operation.Id,default);
        Assert.Equal(OperationState.Partial,result.State);
        Assert.Contains("撤销失败",result.Message);
        Assert.Equal(modified,_photo.Bytes);
    }

    [Fact]
    public async Task UnsupportedTimeAndUnverifiedAlbumNeverReportedAsSuccess()
    {
        _photo.TimeSupported=false;
        var result=await Service().ChangeAsync(File,_target,default);
        Assert.Equal(OperationState.Partial,result.State);
        Assert.Contains(result.Fields!,f=>f.Name=="文件修改时间"&&f.Status==FieldStatus.Unsupported);
        Assert.Contains(result.Fields!,f=>f.Name=="相册拍摄时间"&&f.Status==FieldStatus.Unverified);
    }

    [Fact]
    public async Task HistoryFailureCannotPreventByteRollback()
    {
        var original=_photo.Bytes.ToArray();
        var repository=new FailingFinalRepository(Repo);
        var result=await Service(repository:repository).ChangeAsync(File,_target,default);
        Assert.Equal(OperationState.RolledBack,result.State);
        Assert.Equal(original,_photo.Bytes);
    }

    [Fact]
    public async Task AddedExifCanBeModifiedAgainWithoutRescanningOldFileSize()
    {
        _photo.Bytes = new byte[] {255,216,255,224,0,4,11,22,255,218,0,8,1,1,0,0,63,0,17,34,255,217};
        var oldScan = File;
        var service = Service();
        var first = await service.ChangeAsync(oldScan, _target, default);
        Assert.Equal(OperationState.Partial, first.State);
        Assert.True(_photo.Bytes.Length > oldScan.Size);
        var second = await service.ChangeAsync(oldScan, _target.AddSeconds(1), default);
        Assert.Equal(OperationState.Partial, second.State);
        Assert.Equal(2, _photo.Writes);
    }

    public void Dispose() { if(Directory.Exists(_root))Directory.Delete(_root,true); }

    private sealed class Editor(Action? edited) : IMetadataFileEditor
    {
        public async Task EditOriginalTimeAsync(string path,DateTimeOffset time,CancellationToken ct)
        {
            var bytes=await System.IO.File.ReadAllBytesAsync(path,ct);
            await System.IO.File.WriteAllBytesAsync(path,JpegExifTimePatcher.Patch(bytes,time),ct);
            edited?.Invoke();
        }
    }
    private sealed class MemoryPhoto : IPhotoSource,IPhotoInspector,IPhotoMutator
    {
        public byte[] Bytes=JpegExifTimePatcherTests.Sample(true);
        public long Modified=1600000000000;
        public bool FailNextWrite,TimeSupported=true;
        public int Writes;
        public Task<Stream> OpenOriginalAsync(string id,CancellationToken ct)=>Task.FromResult<Stream>(new MemoryStream(Bytes.ToArray()));
        public async Task ReplaceContentAsync(string id,Stream content,CancellationToken ct)
        {
            Writes++;
            using var buffer=new MemoryStream();
            await content.CopyToAsync(buffer,ct);
            Bytes=buffer.ToArray();
            if(FailNextWrite) { FailNextWrite=false;Bytes=Bytes[..4];throw new IOException("partial write"); }
        }
        public Task<FieldResult> SetModifiedAsync(string id,DateTimeOffset target,CancellationToken ct)
        {
            if(!TimeSupported)return Task.FromResult(new FieldResult("文件修改时间",FieldStatus.Unsupported,"test"));
            Modified=target.ToUnixTimeMilliseconds();
            return Task.FromResult(new FieldResult("文件修改时间",FieldStatus.Verified,"test"));
        }
        public Task<FieldResult> RefreshAlbumAsync(string id,long? taken,long? modified,CancellationToken ct)=>
            Task.FromResult(new FieldResult("相册拍摄时间",TimeSupported?FieldStatus.Verified:FieldStatus.Unverified,"test"));
        public Task<PhotoMetadata> InspectAsync(string id,CancellationToken ct)
        {
            var field=new MetadataField(ReadState.Available,"test");
            var ability=new FieldCapability(WriteCapability.RequiresVerification,"test");
            return Task.FromResult(new PhotoMetadata(field,field,field,field,field,"media",ability,ability,ability,1577836800000,Modified,Bytes.Length));
        }
        public Task<PhotoFolder?> PickFolderAsync()=>throw new NotSupportedException();
        public Task<ScanSummary> ScanAsync(PhotoFolder f,IProgress<ScanUpdate> p,CancellationToken ct)=>throw new NotSupportedException();
        public Task<Stream> OpenThumbnailAsync(string id,CancellationToken ct)=>throw new NotSupportedException();
    }
    private sealed class FailingFinalRepository(IOperationRepository inner) : IOperationRepository
    {
        public Task SaveAsync(OperationRecord record,CancellationToken ct=default) =>
            record.State is OperationState.Partial or OperationState.RollingBack ? Task.FromException(new IOException("history disk error")) : inner.SaveAsync(record,ct);
        public Task<OperationRecord?> GetAsync(string id,CancellationToken ct=default)=>inner.GetAsync(id,ct);
        public Task<IReadOnlyList<OperationRecord>> ListAsync(int limit=200,CancellationToken ct=default)=>inner.ListAsync(limit,ct);
        public Task<AppSettings> LoadSettingsAsync(CancellationToken ct=default)=>inner.LoadSettingsAsync(ct);
        public Task SaveSettingsAsync(AppSettings s,CancellationToken ct=default)=>inner.SaveSettingsAsync(s,ct);
    }
}
