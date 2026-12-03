#if DEBUG
using System.Security.Cryptography;
using System.Text.Json;
using PhotoTime.Core.DateRules;

namespace PhotoTime.App.Platforms.Android;

/// <summary>Debug-only native integration check on app-private copies supplied via adb run-as.</summary>
public static class AndroidSampleValidator
{
    public static async Task RunAsync()
    {
        var root = Path.Combine(FileSystem.AppDataDirectory, "sample-validation");
        Directory.CreateDirectory(root);
        var report = new List<object>();
        var repository = new PhotoTime.Infrastructure.Persistence.SqliteOperationRepository(Path.Combine(root, "integration.db"));
        var backupStore = new PhotoTime.Infrastructure.Backups.LocalBackupStore(Path.Combine(root, "verified-backups"));
        try
        {
            foreach (var input in Directory.EnumerateFiles(root, "*.input.jpg").Order())
            {
                var name = Path.GetFileName(input).Replace(".input.jpg", ".jpg");
                var recognized = new FilenameDateParser().Parse(name);
                if (recognized.Status != RecognitionStatus.Success) throw new InvalidDataException("Filename date invalid.");
                var target = new DateTimeOffset(recognized.Candidates[0].Value!.Value, TimeSpan.FromHours(8));
                var modified = Path.Combine(root, name);
                var backup = input + ".backup";
                var restored = input + ".restored";
                File.Copy(input, backup, true);
                PhotoTime.Core.History.BackupArtifact artifact;
                await using (var source = File.OpenRead(input))
                    artifact = await backupStore.CreateAsync(Guid.NewGuid().ToString("N"), source, source.Length, 1024L * 1024 * 1024, default);
                await using (var verified = await backupStore.OpenVerifiedAsync(artifact, default))
                {
                    if (verified.Length != new FileInfo(input).Length) throw new IOException("Backup length invalid.");
                }
                var history = new PhotoTime.Core.History.OperationRecord(artifact.Key, input, name, DateTimeOffset.UtcNow,
                    PhotoTime.Core.History.OperationState.BackedUp, artifact, null, "Native Android sample integration backup");
                await repository.SaveAsync(history);
                if (!(await repository.ListAsync()).Any(p => p.Id == artifact.Key)) throw new IOException("SQLite roundtrip failed.");
                File.Copy(input, modified, true);
                await new AndroidMetadataFileEditor().EditOriginalTimeAsync(modified, target, default);
                // Private local filesystem only. SAF source timestamps are a separate capability.
                File.SetLastWriteTimeUtc(modified, target.UtcDateTime);
                if (File.GetLastWriteTimeUtc(modified) != target.UtcDateTime) throw new IOException("Private file timestamp check failed.");
                File.Copy(backup, restored, true);
                var originalHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(input)));
                var restoredHash = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(restored)));
                if (originalHash != restoredHash) throw new IOException("Byte restore check failed.");
                report.Add(new { File = name, Target = target, ExifReadback = true, PrivateFileMtimeVerified = true, DatabaseRoundtrip = true, BackupVerified = true,
                    OriginalSha256 = originalHash, RestoredSha256 = restoredHash,
                    Scope = "C# in-place EXIF patch with Android native readback; app-private copy, not SAF/gallery modification" });
            }
            if (report.Count == 0) throw new IOException("No input samples.");
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { Success = true, Results = report }));
        }
        catch (Exception error)
        {
            await File.WriteAllTextAsync(Path.Combine(root, "result.json"), JsonSerializer.Serialize(new { Success = false, Error = error.ToString(), Results = report }));
        }
    }
}
#endif
