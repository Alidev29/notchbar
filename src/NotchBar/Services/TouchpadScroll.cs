using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NotchBar.Services;

/// <summary>
/// Scroll by how far the wheel or touchpad actually moved. WPF's ScrollViewer moves a full step
/// (3 lines) for every wheel message, and a touchpad sends many small ones, so a light swipe flew
/// through the whole page.
/// </summary>
internal static class TouchpadScroll
{
    public static void Attach(ScrollViewer sv) => sv.PreviewMouseWheel += OnWheel;

    static void OnWheel(object sender, MouseWheelEventArgs e)
    {
        var sv = (ScrollViewer)sender;
        if (sv.ScrollableHeight <= 0) return;
        int lines = SystemParameters.WheelScrollLines;
        if (lines <= 0) lines = 3; // "one screen at a time" or unset: the usual 3 lines
        double px = e.Delta / 120.0 * lines * 16; // a full mouse-wheel notch stays 48 px, as before
        sv.ScrollToVerticalOffset(Math.Clamp(sv.VerticalOffset - px, 0, sv.ScrollableHeight));
        e.Handled = true;
    }
}
