using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Security.Cryptography;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.History;

namespace PhotoTime.Application.Processing;

public sealed class PhotoModificationService(IPhotoSource source,
    IMetadataFileEditor editor, IPhotoMutator mutator, IBackupStore backups,
    IOperationRepository repository, PhotoBackupService backupService, string stagingDirectory)
{
    private readonly SemaphoreSlim _gate = new(1);

    public ValueTask<IAsyncDisposable?> BeginBackupBatchAsync(CancellationToken ct) => backupService.BeginBatchAsync(ct);

    private async Task<string> SourceHashAsync(string id, CancellationToken ct)
    {
        using var timing=PerformanceContext.Measure(PerfStage.SourceVerify);
        await using var stream = await source.OpenOriginalAsync(id, ct);
        return Convert.ToHexString(await SHA256.HashDataAsync(stream, ct));
    }

    private async Task<FieldResult[]> RestoreTimesAsync(OperationRecord operation)
    {
        var original = operation.OriginalMetadata;
        var modified = original?.FileModifiedMilliseconds;
        var file = modified is { } ms
            ? await mutator.SetModifiedAsync(operation.SourceId, DateTimeOffset.FromUnixTimeMilliseconds(ms), default)
            : new FieldResult("文件修改时间", FieldStatus.Unverified, "原始修改时间未保存，无法恢复验证");
        var album = await mutator.RefreshAlbumAsync(operation.SourceId, original?.AlbumTakenMilliseconds, modified, default);
        return new[] { new FieldResult("原始图片字节", FieldStatus.Verified, "SHA-256 与备份一致"), file, album };
    }

    public async Task<OperationRecord> ChangeAsync(PhotoFile file, DateTimeOffset target, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        string? stage = null;
        OperationRecord? operation = null;
        var writeAttempted = false;
        try
        {
            operation = await backupService.BackupAsync(file, ct);
            if (operation.State != OperationState.BackedUp) return operation;
            ct.ThrowIfCancellationRequested();
            var metadata = operation.OriginalMetadata!;
            if (metadata.ExifWrite.State != PhotoTime.Core.Metadata.WriteCapability.RequiresVerification)
                throw new UnauthorizedAccessException(metadata.ExifWrite.Reason);
            Directory.CreateDirectory(stagingDirectory);
            stage = Path.Combine(stagingDirectory, operation.Id + ".jpg");
            {
            using var timingStage=PerformanceContext.Measure(PerfStage.Staging);
            await using (var backup = await backups.OpenVerifiedAsync(operation.Backup!, ct))
            await using (var output = new FileStream(stage, FileMode.CreateNew, FileAccess.Write))
                await backup.CopyToAsync(output, ct);
            }
            await editor.EditOriginalTimeAsync(stage, target, ct);
            string writtenHash;
            await using (var input = File.OpenRead(stage))
                writtenHash = Convert.ToHexString(await SHA256.HashDataAsync(input, ct));
            if (await SourceHashAsync(file.Id, ct) != operation.Backup!.Sha256)
            {
                operation = operation with { State = OperationState.Conflict, Message = "源图片在预览/备份后发生变化，未覆盖" };
                await repository.SaveAsync(operation, default);
                return operation;
            }
            ct.ThrowIfCancellationRequested();
            operation = operation with { State = OperationState.Writing, Target = target, WrittenSha256 = writtenHash, Message = "已备份，正在写回；如进程中断需恢复检查" };
            await repository.SaveAsync(operation, ct);
            ct.ThrowIfCancellationRequested();
            writeAttempted = true;
            // Once source commit starts, complete or roll back this item; cancellation stops the next item.
            await using (var input = File.OpenRead(stage))
                await mutator.ReplaceContentAsync(file.Id, input, CancellationToken.None);
            if (await SourceHashAsync(file.Id, default) != writtenHash) throw new IOException("写回后的字节校验失败");
            var fileTime = await mutator.SetModifiedAsync(file.Id, target, default);
            var album = await mutator.RefreshAlbumAsync(file.Id, target.ToUnixTimeMilliseconds(),
                fileTime.Status == FieldStatus.Verified ? target.ToUnixTimeMilliseconds() : null, default);
            var fields = new[] {
                new FieldResult("EXIF 拍摄时间", FieldStatus.Verified, "暂存文件原生回读成功，写回后 SHA-256 与暂存文件一致"),
                fileTime, album, new FieldResult("文件创建时间", FieldStatus.Unsupported, "Android 不提供通用修改文件创建时间的接口") };
            operation = operation with { State = fields.All(f => f.Status == FieldStatus.Verified) ? OperationState.Completed : OperationState.Partial,
                Fields = fields, Message = "图片写回已验证；字段结果分别列出，可从历史撤销" };
            await repository.SaveAsync(operation, default);
            return operation;
        }
        catch (Exception error) when (operation is not null)
        {
            PerformanceContext.Exception(error);
            if (writeAttempted)
            {
                try
                {
                    operation = operation with { State = OperationState.RollingBack, Message = "写回未完成，正在恢复备份：" + error.Message };
                    try { await repository.SaveAsync(operation, default); } catch { /* Restore bytes even if history storage fails. */ }
                    await using (var original = await backups.OpenVerifiedAsync(operation.Backup!, default))
                        await mutator.ReplaceContentAsync(operation.SourceId, original, default);
                    if (await SourceHashAsync(operation.SourceId, default) != operation.Backup!.Sha256)
                        throw new IOException("回滚字节校验失败");
                    var restoredFields = await RestoreTimesAsync(operation);
                    operation = operation with { State = OperationState.RolledBack, Fields = restoredFields,
                        Message = "修改失败，已恢复原始图片字节；时间恢复状态见字段详情：" + error.Message };
                }
                catch (Exception recovery)
                {
            PerformanceContext.Exception(recovery);
                    operation = operation with { State = OperationState.RecoveryRequired, Message = "自动恢复未完成，保留备份，需恢复处理：" + recovery.Message };
                }
            }
            else operation = operation with {
                State = ct.IsCancellationRequested ? OperationState.Cancelled : OperationState.Failed,
                Message = "未写入原图：" + error.Message };
            await repository.SaveAsync(operation, default);
            return operation;
        }
        finally
        {
            try { if (stage is not null && File.Exists(stage)) File.Delete(stage); }
            finally { _gate.Release(); }
        }
    }

    public async Task<OperationRecord> UndoAsync(string operationId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        string? temporary = null;
        OperationRecord? operation = null;
        var attempted = false;
        var priorState = OperationState.Partial;
        try
        {
            operation = await repository.GetAsync(operationId, ct) ?? throw new FileNotFoundException("历史记录不存在");
            if (operation.State is not (OperationState.Partial or OperationState.Completed))
                throw new InvalidOperationException("该记录当前不能普通撤销；中断任务须先恢复检查");
            priorState = operation.State;
            if (operation.Backup is null || operation.WrittenSha256 is null) throw new InvalidDataException("没有可信备份或写入指纹");
            if (await SourceHashAsync(operation.SourceId, ct) != operation.WrittenSha256)
            {
                operation = operation with { State = OperationState.Conflict, Message = "当前图片已被其他操作改变，拒绝覆盖撤销" };
                await repository.SaveAsync(operation, default);
                return operation;
            }
            Directory.CreateDirectory(stagingDirectory);
            temporary = Path.Combine(stagingDirectory, Guid.NewGuid().ToString("N") + ".undo-current");
            await using (var current = await source.OpenOriginalAsync(operation.SourceId, ct))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
                await current.CopyToAsync(output, ct);
            await using (var saved = File.OpenRead(temporary))
                if (Convert.ToHexString(await SHA256.HashDataAsync(saved, ct)) != operation.WrittenSha256)
                    throw new IOException("撤销前图片已发生变化");
            // Fully verify backup before any destructive write.
            await using var original = await backups.OpenVerifiedAsync(operation.Backup, ct);
            ct.ThrowIfCancellationRequested();
            operation = operation with { State = OperationState.Restoring, Message = "正在撤销，备份已验证" };
            await repository.SaveAsync(operation, ct);
            attempted = true;
            await mutator.ReplaceContentAsync(operation.SourceId, original, default);
            if (await SourceHashAsync(operation.SourceId, default) != operation.Backup.Sha256)
                throw new IOException("撤销后原始字节校验失败");
            var fields = await RestoreTimesAsync(operation);
            operation = operation with { State = fields.All(f => f.Status == FieldStatus.Verified) ? OperationState.Restored : OperationState.RestoredPartial,
                Fields = fields, Message = "原始图片字节已恢复；文件时间与相册索引状态分别列出" };
            await repository.SaveAsync(operation, default);
            return operation;
        }
        catch (Exception error) when (operation is not null)
        {
            PerformanceContext.Exception(error);
            if (attempted && temporary is not null)
            {
                try
                {
                    await using (var current = File.OpenRead(temporary))
                        await mutator.ReplaceContentAsync(operation.SourceId, current, default);
                    if (await SourceHashAsync(operation.SourceId, default) != operation.WrittenSha256)
                        throw new IOException("撤销失败后的字节恢复校验失败");
                    if (operation.Target is { } target)
                    {
                        await mutator.SetModifiedAsync(operation.SourceId, target, default);
                        await mutator.RefreshAlbumAsync(operation.SourceId, target.ToUnixTimeMilliseconds(), target.ToUnixTimeMilliseconds(), default);
                    }
                    operation = operation with { State = priorState, Message = "撤销失败，已恢复撤销前图片字节：" + error.Message };
                }
                catch (Exception recovery)
                {
            PerformanceContext.Exception(recovery);
                    operation = operation with { State = OperationState.RecoveryRequired, Message = "撤销及自动恢复未完成，备份保留：" + recovery.Message };
                }
            }
            else operation = operation with { Message = "撤销未执行：" + error.Message };
            await repository.SaveAsync(operation, default);
            return operation;
        }
        finally
        {
            try { if (temporary is not null && File.Exists(temporary)) File.Delete(temporary); }
            finally { _gate.Release(); }
        }
    }
}
