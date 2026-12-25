using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Shima.Interop;

namespace Shima.Core;

internal static partial class TranslationCapture
{
    public const int TextLimit = 3000;
    private const uint RootWindow = 2; // GA_ROOT
    private const int MaxAncestorDepth = 64;
    private static readonly TimeSpan SelectionTimeout = TimeSpan.FromMilliseconds(700);
    private static int _readingSelection;

    public static async Task<(string Text, string Source, string? Error)> ReadAsync(CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var foreground = NativeMethods.GetForegroundWindow();
        var focus = TranslationCopy.FocusedWindow(foreground);
        if (foreground == IntPtr.Zero || focus == IntPtr.Zero || TranslationCopy.Active
            || Interlocked.CompareExchange(ref _readingSelection, 1, 0) != 0)
            return SelectText();

        // 第三方 UI Automation 提供程序可能长时间不返回。超时后让交互继续，
        // 并等待当前后台请求结束后才允许另一项，防止重复按键积累挂起任务。
        var selection = Task.Run(() =>
        {
            try { return ScintillaSelection.TryRead(foreground, focus, token) ?? ReadSelection(foreground); }
            finally { Volatile.Write(ref _readingSelection, 0); }
        });

        try
        {
            var result = await selection.WaitAsync(SelectionTimeout, token);
            if (TranslationCopy.FocusedWindow(foreground) != focus) return SelectText();
            if (result.Source != "copy") return result;
            return await TranslationCopy.ReadAsync(foreground,focus,token);
        }
        catch (TimeoutException)
        {
            return SelectText();
        }
    }

    private static (string Text, string Source, string? Error) ReadSelection(IntPtr foreground)
    {
        try
        {
            if (NativeMethods.GetForegroundWindow() != foreground)
                return SelectText();

            var focused = AutomationElement.FocusedElement;
            if (focused is null) return SelectText();
            if (!TryInspectElement(focused, foreground, inspectPatterns: true,
                    out var textPattern, out var isPassword)) return SelectText();
            if (isPassword) return PasswordField();
            if (textPattern is null || textPattern.SupportedTextSelection == SupportedTextSelection.None)
                return (string.Empty,"copy",null);

            var selection = new StringBuilder();
            foreach (var range in textPattern.GetSelection())
            {
                // UIA may return a collapsed range for the caret.
                if (range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0)
                    continue;
                var enclosingElement = range.GetEnclosingElement();
                if (enclosingElement is null || !TryInspectElement(enclosingElement, foreground, inspectPatterns: false,
                        out _, out isPassword))
                    return SelectText();
                if (isPassword) return PasswordField();
                if (NativeMethods.GetForegroundWindow() != foreground)
                    return SelectText();

                var separatorLength = selection.Length == 0 ? 0 : 1;
                var remaining = TextLimit - selection.Length - separatorLength;
                if (remaining < 0) return TooLong();
                var part = range.GetText(remaining + 1);
                if (string.IsNullOrEmpty(part)) continue;
                if (part.Length > remaining) return TooLong();
                if (separatorLength != 0) selection.Append('\n');
                selection.Append(part);
            }

            var stillFocused = AutomationElement.FocusedElement;
            if (NativeMethods.GetForegroundWindow() != foreground || stillFocused is null ||
                !Automation.Compare(focused, stillFocused))
                return SelectText();

            // Chromium editors can expose a collapsed text range even for a visible selection.
            if (selection.Length == 0 && TranslationCopy.IsCustomEditor(foreground))
                return (string.Empty,"copy",null);
            return FromSelection(selection.ToString());
        }
        catch (Exception ex) when (ex is ElementNotAvailableException or ElementNotEnabledException
            or COMException or Win32Exception or InvalidOperationException or UnauthorizedAccessException
            or NotSupportedException or ArgumentException)
        {
            return SelectText();
        }
    }

    private static bool TryInspectElement(AutomationElement element, IntPtr foreground, bool inspectPatterns,
        out TextPattern? textPattern, out bool isPassword)
    {
        textPattern = null;
        isPassword = false;
        AutomationElement? current = element;
        for (var depth = 0; current is not null && depth < MaxAncestorDepth; depth++)
        {
            var hwnd = (IntPtr)current.Current.NativeWindowHandle;
            // Non-native descendants have no HWND. Prove ownership through their nearest
            // native ancestor, and continue checking for password controls up to the root.
            if (hwnd != IntPtr.Zero && GetAncestor(hwnd, RootWindow) != foreground)
                return false;

            if (current.Current.IsPassword)
            {
                isPassword = true;
                return true;
            }

            if (inspectPatterns && textPattern is null &&
                current.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
                textPattern = (TextPattern)pattern;

            if (hwnd == foreground)
                return true;

            current = TreeWalker.RawViewWalker.GetParent(current);
        }

        // Fail closed when UIA cannot show that this element belongs to the original window.
        return false;
    }

    private static (string Text, string Source, string? Error) FromSelection(string value)
    {
        var text = value.Trim();
        return text.Length switch
        {
            0 => SelectText(),
            > TextLimit => TooLong(),
            _ => (text, "selection", null),
        };
    }

    private static (string Text, string Source, string? Error) SelectText() => (string.Empty, "blocked", Loc.Pick(
        "Select text in the active window, then press the translation shortcut again.",
        "请在当前窗口重新选中文本，再按翻译快捷键。"));

    private static (string Text, string Source, string? Error) TooLong() => (string.Empty, "blocked", Loc.Pick(
        $"Select up to {TextLimit} characters and try again.",
        $"请选中不超过 {TextLimit} 个字符的文本后重试。"));

    private static (string Text, string Source, string? Error) PasswordField() => (string.Empty, "blocked", Loc.Pick(
        "Select text outside the password field and try again.",
        "请在密码输入框以外重新选中文本后重试。"));

    [LibraryImport("user32.dll")]
    private static partial IntPtr GetAncestor(IntPtr window, uint flags);
}
