using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using DesktopNook.Core;

namespace DesktopNook.App;

internal static class ReviewFixVerification
{
    internal static async Task Run(string root)
    {
        Directory.CreateDirectory(root);
        var checks = new List<string>(); string? failure = null;
        try
        {
            foreach (bool modal in new[] { false, true })
            {
                var owner = new Window { Width = 400, Height = 240, Left = 80, Top = 80, WindowStyle = WindowStyle.None,
                    AllowsTransparency = true, Background = Brushes.Transparent, ShowInTaskbar = false,
                    Content = new Border { Background = Brushes.LightGray } };
                using var gate = new PanelPresentation(owner); int handled = 0;
                DispatcherUnhandledExceptionEventHandler handler = (_, args) =>
                {
                    if (args.Exception.Message != "review-render-failure") return;
                    args.Handled = true; handled++;
                    if (!modal) return;
                    var dialog = new Window { Width = 280, Height = 100, Owner = owner, ShowInTaskbar = false,
                        Content = new TextBlock { Text = "隔离回归：已处理渲染异常", Margin = new Thickness(10) } };
                    var close = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
                    close.Tick += (_, _) => { close.Stop(); dialog.Close(); };
                    close.Start(); dialog.ShowDialog(); close.Stop();
                };
                Application.Current.DispatcherUnhandledException += handler;
                try
                {
                    owner.Show(); gate.Queue(_ => throw new InvalidOperationException("review-render-failure"));
                    await Task.Delay(1000);
                    Check(handled == 1 && owner.Opacity == 1 && !gate.Pending && !gate.Masked,
                        modal ? "模态错误提示后恢复完整可见性并释放显示保护" : "无后续渲染帧时异常也立即释放显示保护和透明度");
                    gate.Queue(_ => owner.Opacity = 1); await Task.Delay(600);
                    Check(owner.Opacity == 1 && !gate.Pending && !gate.Masked, "渲染失败后可再次正常呈现");
                }
                finally { Application.Current.DispatcherUnhandledException -= handler; owner.Close(); }
            }
            VerifyText(root, Check);
        }
        catch (Exception error) { failure = error.ToString(); }
        finally
        {
            File.WriteAllText(Path.Combine(root, "review-fix-verification.json"), JsonSerializer.Serialize(new
                { success = failure is null, passed = checks.Count, checks, failure }, new JsonSerializerOptions { WriteIndented = true }));
            Application.Current.Shutdown(failure is null ? 0 : 1);
        }
        void Check(bool condition, string message) { if (!condition) throw new Exception(message); checks.Add(message); }
    }

    private static void VerifyText(string root, Action<bool, string> check)
    {
        foreach (string newline in new[] { "\n", "\r\n", "\r" })
        {
            string text = "甲" + newline + "乙末"; int start = 1 + newline.Length;
            var store = new NotesStore(Path.Combine(root, "notes-" + newline.Length + "-" + (int)newline[0]));
            var draft = store.Draft(); var project = NotesStore.AddProject(draft, "换行回归");
            draft.Notes.Add(new() { ProjectId = project.Id, Text = text, BodyStrikes = [new(start, 1)],
                BodyBolds = [new(start, 1)], BodyHighlights = [new(start, 1, "#FFF0A6")] });
            store.Commit(draft); var note = new NotesStore(Path.GetDirectoryName(store.DirectoryPath)!).State.Notes.Single();
            var editor = new NoteTextEditor(note.Text, note.BodyStrikes, highlights: note.BodyHighlights, bolds: note.BodyBolds);
            editor.SelectCharacters(2, 1);
            check(editor.PlainText == "甲\n乙末" && editor.Selection.Text == "乙" && editor.SelectionIsBold() && editor.SelectionIsStruck() &&
                editor.ReadHighlights()?.Single() == new NoteHighlightRange(2, 1, "#FFF0A6"), "有效原文格式通过换行映射落到相同文字");
            draft = store.Draft(); note = draft.Notes.Single();
            (note.Text, note.BodyStrikes) = editor.ReadContent(); note.BodyBolds = editor.ReadBolds(); note.BodyHighlights = editor.ReadHighlights();
            store.Commit(draft); note = new NotesStore(Path.GetDirectoryName(store.DirectoryPath)!).State.Notes.Single();
            check(note.Text == "甲\n乙末" && note.BodyBolds?.Single() == new NoteBoldRange(2, 1) &&
                note.BodyStrikes?.Single() == new NoteStrikeRange(2, 1) && note.BodyHighlights?.Single() == new NoteHighlightRange(2, 1, "#FFF0A6"),
                "编辑器格式保存重读后仍保留原字符的加粗、删除线与标注");
        }
        var across = new NoteTextEditor("甲\r\n乙\r丙\n丁", [new(0, 8)], highlights: [new(0, 8, "#FFF0A6")], bolds: [new(0, 8)]);
        check(across.PlainText == "甲\n乙\n丙\n丁", "跨混合换行的格式不复制或吞掉文字");
        foreach (int offset in new[] { 0, 2, 4, 6 })
        {
            across.SelectCharacters(offset, 1);
            check(across.SelectionIsBold() && across.SelectionIsStruck(), "跨换行格式覆盖原先的每个可见字符");
        }
        var boundary = new NoteTextEditor("甲\r\n乙", [new(1, 1)], bolds: [new(2, 1)]);
        check(boundary.PlainText == "甲\n乙", "CRLF 内部格式边界不产生重复换行");
    }
}
