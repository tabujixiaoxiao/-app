using PhotoTime.Core.History;

namespace PhotoTime.Application.Abstractions;

public interface IOperationRepository
{
    Task SaveAsync(OperationRecord operation, CancellationToken cancellationToken = default);
    Task<OperationRecord?> GetAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<OperationRecord>> ListAsync(int limit = 200, CancellationToken cancellationToken = default);
    Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken = default);
    Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default);
}
