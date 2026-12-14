using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using DesktopNook.Core;

namespace DesktopNook.App;

public partial class MainWindow
{
    internal void ResumePanelInput(StandbyHost.PanelInput input)
    {
        if (!IsVisible || WindowState != WindowState.Normal || _allowExit) return;
        if (input.Message == 0x200)
        {
            var button = FindVisualChildren<Button>(Icons).FirstOrDefault(b => b.Tag is NookItem item && item.Id == input.ItemId);
            if (button?.Tag is NookItem source && Mouse.LeftButton == MouseButtonState.Pressed)
                BeginIconDrag(button, source);
            return;
        }
        if (input.Message == 0x100)
        {
            MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            return;
        }
        // A display change may have reflowed the controls while the editor loaded.
        var dpi = VisualTreeHelper.GetDpi(Surface);
        if (Math.Abs(Surface.ActualWidth * dpi.DpiScaleX - input.Width) > 1 ||
            Math.Abs(Surface.ActualHeight * dpi.DpiScaleY - input.Height) > 1) return;
        var point = new Point(input.X * Surface.ActualWidth, input.Y * Surface.ActualHeight);
        var target = VisualTreeHelper.HitTest(Surface, point)?.VisualHit;
        for (var element = target; element is not null; element = VisualTreeHelper.GetParent(element))
        {
            if (input.Message == 0x20a)
            {
                if (element is ScrollViewer scroll && scroll.ScrollableHeight > 0)
                {
                    int delta = unchecked((short)(input.Value.ToInt64() >> 16));
                    scroll.ScrollToVerticalOffset(scroll.VerticalOffset - delta * .4);
                    return;
                }
                continue;
            }
            if (element is not Control { IsEnabled: true } control) continue;
            if (input.Message == 0x205)
            {
                if (control is Button { Tag: NookItem item } icon && item.Id == input.ItemId) { ShowIconMenu(icon, item); return; }
                if (control is Button { Tag: string id } tab && Tabs.Children.Contains(tab))
                {
                    CategoryMenu(tab, id);
                    return;
                }
                if (control is TextBoxBase editor) { editor.Focus(); return; }
                if (control is Button project && _projectTabs.Children.Contains(project))
                {
                    project.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Right)
                    { RoutedEvent = MouseRightButtonUpEvent });
                    return;
                }
                continue;
            }
            if (control is TextBoxBase field)
            {
                field.Focus();
                var relative = Surface.TranslatePoint(point, field);
                if (field is TextBox text) text.CaretIndex = Math.Max(0, text.GetCharacterIndexFromPoint(relative, true));
                if (field is RichTextBox rich && rich.GetPositionFromPoint(relative, true) is { } position)
                    rich.CaretPosition = position;
                return;
            }
            if (control is CheckBox check)
            {
                check.IsChecked = check.IsChecked != true;
                check.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, check));
                return;
            }
            if (control is Button button)
            {
                if (button.Tag is not NookItem && button != ClosePanelButton && button != HidePanelButton)
                    button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                return;
            }
        }
    }
}
