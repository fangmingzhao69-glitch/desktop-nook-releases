using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DesktopNook.Core;

namespace DesktopNook.App;

internal static class FeatureVerification
{
    internal static async Task Run(MainWindow main, string root)
    {
        var checks = new List<string>();
        string? failure = null;
        Window? other = null;
        try
        {
            if (!App.IsSandbox) throw new InvalidOperationException("仅允许隔离验证。");
            main.KeepOpenForVerification = true;
            main.FinishPanelMotion();
            var pin = main.PinButton;
            main.UpdateLayout();
            Snapshot(main, "pin-unpinned");
            pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            main.UpdateLayout();
            Snapshot(main, "pin-pinned");
            Check(App.Options.PanelPinned, "顶栏图钉启用保持展开");
            App.Options.VisualStyle = "crystal";
            App.Options.ThemeMode = "dark";
            App.Options.WriteWindowSize(App.Options.ReadWindowSize());
            var saved = new StartupOptions(preferencesPath: Path.Combine(App.Store.DataDirectory, "preferences.json"), fileOnly: true);
            Check(saved.PanelPinned && saved.VisualStyle == "crystal" && saved.ThemeMode == "dark", "主题和尺寸修改、重新读取均保留钉住偏好");
            main.KeepOpenForVerification = false;
            other = new Window { Title = "折页隔离焦点验收", Width = 180, Height = 90, Topmost = true };
            other.Show();
            other.Activate();
            await Task.Delay(700);
            Check(!main.IsActive && main.WindowState == WindowState.Normal, "切换至其他窗口后钉住面板仍展开");
            other.Close(); other = null;
            main.KeepOpenForVerification = true;
            main.ShowPanel();
            main.TogglePanel();
            await Task.Delay(650);
            Check(main.WindowState == WindowState.Minimized, "钉住时仍能主动收起面板");
            main.ShowPanel();
            pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(!App.Options.PanelPinned && AutomationProperties.GetName(pin) == "钉住面板", "取消钉住恢复原操作状态");

            var category = NotesStore.AddProject(main.NotesDraft, "功能验收");
            var note = new ProjectNote { ProjectId = category.Id, Title = "便签文字格式", Kind = "text", Text = "常用与灵感，折页之间。\n选中文字可以加粗和标注。" };
            main.NotesDraft.Notes.Add(note);
            main.NotesStore.Commit(main.NotesDraft);
            main.RenderNotes();
            await Layout();
            var editor = Find<NoteTextEditor>(main.NotesHost).Single();
            editor.Focus(); editor.SelectCharacters(0, 5);
            var bold = Find<Button>(main.NotesHost).Single(button => AutomationProperties.GetAutomationId(button) == "NotesFormatBold");
            bold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(note.BodyBolds?.SequenceEqual([new NoteBoldRange(0, 5)]) == true && editor.SelectionIsBold(), "通过统计行为选中文字加粗");
            editor.Highlight("#BBEEDF");
            editor.ToggleStrike();
            Check(main.FlushNotes(false), "加粗、标注、删除线同时保存");
            var reloaded = new NotesStore(App.Store.DataDirectory).State.Notes.Single();
            Check(reloaded.BodyBolds?.SequenceEqual(note.BodyBolds!) == true && reloaded.BodyHighlights?.Length == 1 && reloaded.BodyStrikes?.Length == 1,
                "重新读取保留三种重叠格式");
            main.RenderNotes(); await Layout();
            editor = Find<NoteTextEditor>(main.NotesHost).Single();
            editor.SelectCharacters(0, 5);
            Check(editor.SelectionIsBold() && editor.ReadHighlights()?.Length == 1 && editor.SelectionIsStruck(), "重绘便签恢复三种格式");
            editor.SelectCharacters(0, 0); editor.Selection.Text = "新";
            Check(editor.ReadBolds()?.Any(range => range.Start <= 1 && range.Start + range.Length >= 6) == true, "在格式文字前输入后加粗随文字移动");
            editor.Undo();
            editor.SelectCharacters(0, 5);
            bold = Find<Button>(main.NotesHost).Single(button => AutomationProperties.GetAutomationId(button) == "NotesFormatBold");
            bold.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Check(editor.ReadBolds() is null, "同一按钮可以取消加粗");
            editor.ToggleBold();
            main.FlushNotes(false);
            Check(NotesMarkdown.Export(main.NotesDraft, note).Contains("<strong>常用与灵感</strong>"), "Markdown 导出保留加粗");

            object? linkShell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell")!);
            try
            {
                foreach (var sample in new[] { ("资源管理器", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe")),
                    ("命令提示符", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe")), ("折页", Environment.ProcessPath!) })
                {
                    string shortcut = Path.Combine(App.Store.DesktopRoots[0], sample.Item1 + ".lnk");
                    object link = ((dynamic)linkShell!).CreateShortcut(shortcut);
                    try { ((dynamic)link).TargetPath = sample.Item2; ((dynamic)link).Save(); }
                    finally { Marshal.FinalReleaseComObject(link); }
                    App.Store.Collect(shortcut, "office");
                }
            }
            finally { if (linkShell is not null) Marshal.FinalReleaseComObject(linkShell); }
            main.Render(); await Layout();
            for (int wait = 0; wait < 80 && Find<ShellIcon>(main.Icons).Any(icon => icon.Source is null || ReferenceEquals(icon.Source, ShellIntegration.AppIcon)); wait++)
                await Task.Delay(50);
            var collectedIcons = Find<ShellIcon>(main.Icons).ToList();
            Check(collectedIcons.Count == 3 && collectedIcons.All(icon => icon.Source is BitmapSource bitmap &&
                !ReferenceEquals(bitmap, ShellIntegration.AppIcon) && bitmap.PixelWidth >= ShellIcon.PixelSize(icon.Width, 1, VisualTreeHelper.GetDpi(icon).DpiScaleX)),
                "合成收纳项加载高分辨率原图资源，图像本身保持不透明");
            Check(collectedIcons.All(icon => icon.Opacity == 1) && ShellIntegration.CachedIconBytes <= ShellIntegration.IconCache.Limit,
                "图标不跟随玻璃背景变淡，图标缓存仍在八 MiB 预算内");

            var backdrop = GlassMaterialVerification.ReferenceBackdrop();
            other = new Window { Title = "玻璃隔离背景", WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                Left = main.Left - 80, Top = main.Top - 80, Width = main.ActualWidth + 160, Height = main.ActualHeight + 160, Content = backdrop };
            other.Show(); GroupPreviewVerification.PlaceBehind(other, main); main.Activate();
            foreach (var mode in new[] { "light", "dark" })
            {
                ThemePalette.Apply(mode);
                foreach (var style in PanelVisualStyle.Choices)
                {
                    PanelVisualStyle.Select(style.Id);
                    main.UpdateLayout();
                    Check(main.Surface.Background is SolidColorBrush && main.GlassSheen.IsHitTestVisible == false,
                        mode + " / " + style.Name + " 保留可用表面和输入");
                }
                PanelVisualStyle.Select("crystal");
                main.FinishPanelMotion();
                main.Activate();
                await Layout();
                await Task.Delay(200);
                var markedEditor = Find<NoteTextEditor>(main.NotesHost).Single();
                markedEditor.SelectCharacters(0, 5);
                Check(markedEditor.Selection.GetPropertyValue(System.Windows.Documents.TextElement.ForegroundProperty) is SolidColorBrush markedInk &&
                    markedInk.Color == FoldTheme.LabelOn((Color)ColorConverter.ConvertFromString("#BBEEDF")),
                    mode + " 模式切换后背景标注文字保持依据底色选择的对比前景");
                Snapshot(main, "glass-" + mode);
                pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                main.UpdateLayout();
                Snapshot(main, "pin-pinned-" + mode);
                pin.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                GroupPreviewVerification.Snapshot(main, Path.Combine(root, "glass-" + mode + "-native.png"));
            }
            App.Options.VisualStyle = "paper"; PanelVisualStyle.Select("paper");
            var themeSettings = new SettingsWindow(main);
            try
            {
                themeSettings.SelectPage("常规");
                themeSettings.Show();
                await Layout();
                var delay = Find<ComboBox>(themeSettings).Single(control =>
                    AutomationProperties.GetAutomationId(control) == "Settings-Standby");
                Check(delay.SelectedIndex == 0 && saved.StandbyMinutes == 0, "旧配置默认不休眠");
                Snapshot(themeSettings, "standby-options");
                delay.SelectedIndex = 2;
                App.Options.PersistForUpdate();
                Check(saved.StandbyMinutes == 15, "收起后休眠选项在升级保存后仍可读取");
                delay.SelectedIndex = 0;
                Check(saved.StandbyMinutes == 0, "可关闭收起后休眠");
                themeSettings.SelectPage("外观"); await Layout();
                Find<Button>(themeSettings).Single(button => AutomationProperties.GetAutomationId(button) == "Settings-Color-glass")
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Layout();
                Check(ThemePalette.Family.IsGlass && ((SolidColorBrush)main.Surface.Background).Color.A < 255 &&
                    !Find<ComboBox>(themeSettings).Any(control => AutomationProperties.GetAutomationId(control) == "Settings-VisualStyle"),
                    "独立玻璃主题自动应用整套配色与材质，无需风格开关");
                Check(App.Options.ColorTheme == "glass" && App.Options.VisualStyle == "paper", "选择玻璃主题保存主题标识并保留其他主题原风格");
                foreach (var mode in new[] { "light", "dark" })
                {
                    Find<Button>(themeSettings).Single(button => AutomationProperties.GetAutomationId(button) == "Settings-Theme-" + mode)
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await Layout();
                    Check(ThemePalette.Family.IsGlass && ThemePalette.Mode == mode, mode + " 模式保留独立玻璃主题");
                    Snapshot(themeSettings, "glass-theme-settings-" + mode); Snapshot(main, "glass-theme-" + mode);
                    themeSettings.Hide(); main.FinishPanelMotion(); GroupPreviewVerification.PlaceBehind(other, main); main.Activate();
                    await Task.Delay(160);
                    GroupPreviewVerification.Snapshot(main, Path.Combine(root, "clear-glass-" + mode + ".png"));
                    themeSettings.Show(); await Layout();
                }
            }
            finally { themeSettings.Close(); }
            await GlassMaterialVerification.CheckSurface(main, other, root, Check);
            other.Close(); other = null;
            var session = new TaskbarAppearanceSession(new TaskbarAppearanceStore(Path.Combine(root, "appearance")), new QuietBackend());
            var settings = new Window { Width = 540, Height = 620, Title = "任务栏设置验收", Owner = main };
            try
            {
                var page = new TaskbarAppearancePage(settings, session);
                settings.Content = page;
                UiDialogs.Chrome(settings);
                settings.Show(); await Task.Delay(250); await Layout(); settings.UpdateLayout();
                var advanced = Find<Expander>(settings).Single();
                Check(!advanced.IsExpanded && Find<Button>(settings).Any(button => AutomationProperties.GetAutomationId(button) == "AppearanceApply"), "任务栏高级选项默认折叠且应用入口可见");
                Snapshot(settings, "taskbar-simple");
                advanced.IsExpanded = true; settings.UpdateLayout();
                Check(Find<ListBox>(settings).Any(control => AutomationProperties.GetAutomationId(control) == "AppearanceScene"), "场景直接选择，辅助选项单独折叠");
            }
            finally { settings.Close(); }
            UiMotion.Configure("off");
            Exception? colorFailure = null;
            _ = main.Dispatcher.BeginInvoke(() =>
            {
                var picker = Application.Current.Windows.OfType<Window>().Single(window => window.Title == "选择任务栏颜色");
                try
                {
                    picker.UpdateLayout();
                    var standard = Find<Button>(picker).Where(button => AutomationProperties.GetAutomationId(button).StartsWith("ColorSwatch-", StringComparison.Ordinal)).ToList();
                    Check(standard.Count == 30 && standard.All(button => button.Content is StackPanel content &&
                        content.Children.OfType<Border>().Single().ActualWidth >= 24 && content.Children.OfType<TextBlock>().Single().Text.Length > 0),
                        "30 个标准色色块带可见颜色名称");
                    standard.Single(button => AutomationProperties.GetName(button) == "暖灰 #B9ADA1")
                        .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    picker.UpdateLayout();
                    Snapshot(picker, "standard-colors");
                    picker.DialogResult = true;
                }
                catch (Exception error) { colorFailure = error; picker.DialogResult = false; }
            }, DispatcherPriority.ContextIdle);
            var selectedColor = TaskbarColorPicker.Choose(main, "#152D42");
            if (colorFailure is not null) throw colorFailure;
            Check(selectedColor == "#B9ADA1", "点击标准色后确认返回准确颜色值");
            var activeEditor = Find<NoteTextEditor>(main.NotesHost).Single();
            activeEditor.SelectAll(); activeEditor.Selection.Text = "后台任务的第一份草稿";
            main.SaveNotesInBackground();
            activeEditor.SelectAll(); activeEditor.Selection.Text = "后台任务执行后的最终草稿";
            for (int n = 0; n < 35 && !SavedNewest(); n++) await Task.Delay(100);
            Check(SavedNewest(), "后台保存期间发生的编辑继续写入且版本不倒退");

            bool SavedNewest() => new NotesStore(App.Store.DataDirectory).State.Notes.Any(record =>
                record.Text.Contains("后台任务执行后的最终草稿", StringComparison.Ordinal));

        }
        catch (Exception error) { failure = error.ToString(); }
        finally
        {
            other?.Close();
            File.WriteAllText(Path.Combine(root, "features-verification.json"), JsonSerializer.Serialize(new { success = failure is null, passed = checks.Count, checks, failure }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(failure is null ? 0 : 1);
        }
        void Check(bool value, string name) { if (!value) throw new Exception(name); checks.Add(name); }
        async Task Layout() => await main.Dispatcher.InvokeAsync(() => main.UpdateLayout(), DispatcherPriority.ContextIdle);
        void Snapshot(Window window, string name)
        {
            var bitmap = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(window);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(root, name + ".png")); encoder.Save(file);
        }
    }
    private static IEnumerable<T> Find<T>(DependencyObject parent) where T : DependencyObject
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) yield return match;
            foreach (var item in Find<T>(child)) yield return item;
        }
    }
    private sealed class QuietBackend : ITaskbarAppearanceBackend
    {
        public string? Restriction => null;
        public bool NeedsDownload => false;
        public bool Running => false;
        public Task ApplyAsync(TaskbarAppearanceSettings settings, bool allowDownload) => Task.CompletedTask;
        public bool Stop() => true;
    }
}
