namespace PhotoTime.App.Services;

public interface IUserConfirmation
{
    Task<bool> ConfirmAsync(string title, string detail);
}

public sealed class UserConfirmation : IUserConfirmation
{
    public Task<bool> ConfirmAsync(string title, string detail) =>
        Shell.Current.DisplayAlertAsync(title, detail, "确认", "取消");
}
