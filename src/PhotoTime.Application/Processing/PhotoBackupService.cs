using PhotoTime.Application.Performance;
using PhotoTime.Core.Performance;
using System.Security.Cryptography;
using PhotoTime.Application.Abstractions;
using PhotoTime.Core.History;

namespace PhotoTime.Application.Processing;

public sealed class PhotoBackupService(IPhotoSource source, IPhotoInspector inspector,
    IBackupStore backups, IOperationRepository repository)
{
    public ValueTask<IAsyncDisposable?> BeginBatchAsync(CancellationToken cancellationToken) => backups.BeginBatchAsync(cancellationToken);

    public async Task<OperationRecord> BackupAsync(PhotoFile file, CancellationToken cancellationToken)
    {
        var operation = new OperationRecord(Guid.NewGuid().ToString("N"), file.Id, file.Name,
            DateTimeOffset.UtcNow, OperationState.BackingUp, null, null, "开始备份；尚未修改原图");
        await repository.SaveAsync(operation, cancellationToken);
        try
        {
            var settings = await repository.LoadSettingsAsync(cancellationToken);
            operation = operation with { OriginalMetadata = await inspector.InspectAsync(file.Id, cancellationToken) };
            await repository.SaveAsync(operation, cancellationToken);
            await using (var input = await source.OpenOriginalAsync(file.Id, cancellationToken))
            {
                var artifact = await backups.CreateAsync(operation.Id, input, operation.OriginalMetadata.FileSize ?? file.Size,
                    (long)settings.BackupLimitMb * 1024 * 1024, cancellationToken);
                operation = operation with { Backup = artifact };
            }
            // Detect sources that changed during copying, even if their byte length stayed the same.
            using (PerformanceContext.Measure(PerfStage.BackupSourceVerify))
            await using (var current = await source.OpenOriginalAsync(file.Id, cancellationToken))
            {
                var hash = Convert.ToHexString(await SHA256.HashDataAsync(current, cancellationToken));
                if (hash != operation.Backup!.Sha256) throw new IOException("源图片在备份期间发生变化，不能将此备份作为修改依据。");
            }
            operation = operation with { State = OperationState.BackedUp, Message = "原始字节备份及回读校验通过；原图未修改" };
        }
        catch (Exception error)
        {
            PerformanceContext.Exception(error);
            operation = operation with {
                State = cancellationToken.IsCancellationRequested ? OperationState.Cancelled : OperationState.Failed,
                Message = cancellationToken.IsCancellationRequested ? "备份已取消；原图未修改" : error.Message };
        }
        // Persist final state even when the user cancelled. If persistence fails, do not report success.
        await repository.SaveAsync(operation, CancellationToken.None);
        return operation;
    }
}
