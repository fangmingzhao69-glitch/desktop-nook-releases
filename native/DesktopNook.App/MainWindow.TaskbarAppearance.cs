using System.Windows;
using DesktopNook.Core;

namespace DesktopNook.App;

public partial class MainWindow
{
    private TaskbarAppearanceSession? _taskbarAppearance;
    private bool _startingTaskbarAppearance;

    private void InitializeTaskbarAppearance()
    {
        _taskbarAppearance = StandbyHost.TakeAppearance();
        if (App.IsSandbox) return;
        SessionEndingCancelEventHandler ending = (_, args) =>
        {
            if (!args.Cancel) _taskbarAppearance?.Stop();
        };
        Application.Current.SessionEnding += ending;
        Closed += (_, _) => Application.Current.SessionEnding -= ending;
        if (_taskbarAppearance is null) _ = RestoreSavedTaskbarAppearanceAsync();
    }

    internal bool StartingTaskbarAppearance => _startingTaskbarAppearance;

    internal TaskbarAppearanceSession TaskbarAppearance()
    {
        if (_taskbarAppearance is not null) return _taskbarAppearance;
        var store = new TaskbarAppearanceStore(Store.DataDirectory);
        var backend = new NativeTaskbarBackend(store.DirectoryPath, App.IsSandbox);
        return _taskbarAppearance = new TaskbarAppearanceSession(store, backend);
    }

    private async Task RestoreSavedTaskbarAppearanceAsync()
    {
        if (App.IsSandbox || _startingTaskbarAppearance) return;
        _startingTaskbarAppearance = true;
        try
        {
            var session = TaskbarAppearance();
            if (session.Saved.UsesComponent) await session.StartSavedAsync();
            if (session.ConnectionNotice is { } notice) SetStatus(notice);
        }
        catch (Exception ex) { SetStatus("任务栏外观：" + ex.Message); }
        finally { _startingTaskbarAppearance = false; }
    }

    private bool StopTaskbarAppearance()
    {
        if (_startingTaskbarAppearance)
        {
            SetStatus("正在启动任务栏外观组件，请稍后重试。");
            return false;
        }
        if (_taskbarAppearance?.Stop() != false) return true;
        SetStatus("任务栏外观组件尚未退出，请稍后重试。");
        return false;
    }
}
