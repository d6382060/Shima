using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Shima.Core;

internal static class ScintillaSelection
{
    private const uint GetLength = 2006;
    private const uint GetCharAt = 2007;
    private const uint GetCodePage = 2137;
    private const uint GetSelectionStart = 2143;
    private const uint GetSelectionEnd = 2145;
    private const uint GetDocPointer = 2357;
    private const uint GetSelectionMode = 2423;
    private const uint GetSelections = 2570;
    private const uint RootWindow = 2;
    private const uint SendMessageFlags = 0x0001 | 0x0002 | 0x0020; // BLOCK, ABORTIFHUNG, ERRORONEXIT
    private const int MaximumUtf8BytesPerCharacter = 4;
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromMilliseconds(480);
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

    internal static (string Text, string Source, string? Error)? TryRead(
        IntPtr foreground, IntPtr focus, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (foreground == IntPtr.Zero || focus == IntPtr.Zero) return null;
        var className = new StringBuilder(32);
        if (RealGetWindowClass(focus, className, (uint)className.Capacity) != "Scintilla".Length
            || !string.Equals(className.ToString(), "Scintilla", StringComparison.Ordinal))
            return null;

        var thread = GetWindowThreadProcessId(focus, out var process);
        var foregroundThread = GetWindowThreadProcessId(foreground, out var foregroundProcess);
        if (thread == 0 || foregroundThread == 0 || process != foregroundProcess || !HasOriginalFocus())
            return SelectionUnavailable();

        var started = Stopwatch.GetTimestamp();
        if (!TryReadState(out var state)) return SelectionUnavailable();
        if (state.Mode == 1 || state.Mode == 3 || state.Count != 1)
            return Blocked("Select a single continuous passage in the editor.",
                "请在编辑器中选中一段连续的文本。");
        if (state.Document == 0 || state.Start < 0 || state.End <= state.Start || state.End > state.Length)
            return SelectionUnavailable();
        if (state.End - state.Start > TranslationCapture.TextLimit * MaximumUtf8BytesPerCharacter)
            return TooLong();

        var bytes = new byte[state.End - state.Start];
        for (int index = 0; index < bytes.Length; index++)
        {
            if (index % 32 == 0 && (!HasOriginalFocus() || !TryReadState(out var current) || current != state))
                return SelectionUnavailable();
            if (!TryGet(GetCharAt, (nuint)(state.Start + index), out var value) || value is < -128 or > 255)
                return SelectionUnavailable();
            bytes[index] = unchecked((byte)value);
        }

        if (!TryReadState(out var after) || after != state || !HasOriginalFocus())
            return SelectionUnavailable();
        token.ThrowIfCancellationRequested();

        try
        {
            var codePage = state.CodePage == 0 ? (int)GetAnsiCodePage() : state.CodePage;
            var encoding = codePage == Encoding.UTF8.CodePage ? StrictUtf8
                : CodePagesEncodingProvider.Instance.GetEncoding(
                    codePage, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (encoding is null || bytes.AsSpan().Contains((byte)0)) return EncodingUnavailable();
            var text = encoding.GetString(bytes).Trim();
            return text.Length switch
            {
                0 => SelectionUnavailable(),
                > TranslationCapture.TextLimit => TooLong(),
                _ => (text, "selection", null),
            };
        }
        catch (ArgumentException)
        {
            return EncodingUnavailable();
        }

        bool HasOriginalFocus()
        {
            var info = new GuiThreadInfo { Size = (uint)Marshal.SizeOf<GuiThreadInfo>() };
            return GetForegroundWindow() == foreground
                && GetAncestor(focus, RootWindow) == foreground
                && GetWindowThreadProcessId(focus, out var activeProcess) == thread
                && activeProcess == process
                && GetGUIThreadInfo(foregroundThread, ref info)
                && info.Focus == focus;
        }

        bool TryGet(uint message, nuint parameter, out nint value)
        {
            token.ThrowIfCancellationRequested();
            value = 0;
            var remaining = ReadTimeout - Stopwatch.GetElapsedTime(started);
            return remaining > TimeSpan.Zero
                && SendMessageTimeout(focus, message, parameter, 0, SendMessageFlags,
                    (uint)Math.Clamp(Math.Ceiling(remaining.TotalMilliseconds), 1, 45), out value) != 0;
        }

        bool TryReadState(out SelectionState value)
        {
            value = default;
            if (!TryGet(GetDocPointer, 0, out var document)
                || !TryGet(GetLength, 0, out var length) || length < 0
                || !TryGet(GetSelectionStart, 0, out var start) || start < 0
                || !TryGet(GetSelectionEnd, 0, out var end) || end < 0
                || !TryGet(GetCodePage, 0, out var codePage) || codePage is < 0 or > int.MaxValue
                || !TryGet(GetSelections, 0, out var count) || count < 1
                || !TryGet(GetSelectionMode, 0, out var mode) || mode is < 0 or > 4)
                return false;
            value = new(document, length, start, end, (int)codePage, count, mode);
            return true;
        }
    }

    private readonly record struct SelectionState(
        nint Document, nint Length, nint Start, nint End, int CodePage, nint Count, nint Mode);

    private static (string Text, string Source, string? Error) SelectionUnavailable() => Blocked(
        "Select text in the editor, then press the translation shortcut again.",
        "请在编辑器中重新选中文本，再按翻译快捷键。");

    private static (string Text, string Source, string? Error) EncodingUnavailable() => Blocked(
        "Could not read the editor's text encoding.",
        "无法读取编辑器的文本编码。");

    private static (string Text, string Source, string? Error) TooLong() => Blocked(
        $"Select up to {TranslationCapture.TextLimit} characters and try again.",
        $"请选中不超过 {TranslationCapture.TextLimit} 个字符的文本后重试。");

    private static (string Text, string Source, string? Error) Blocked(string english, string chinese) =>
        (string.Empty, "blocked", Loc.Pick(english, chinese));

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiThreadInfo
    {
        public uint Size;
        public uint Flags;
        public IntPtr Active;
        public IntPtr Focus;
        public IntPtr Capture;
        public IntPtr MenuOwner;
        public IntPtr MoveSize;
        public IntPtr Caret;
        public int CaretLeft;
        public int CaretTop;
        public int CaretRight;
        public int CaretBottom;
    }

    [DllImport("user32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, EntryPoint = "RealGetWindowClassW")]
    private static extern uint RealGetWindowClass(IntPtr window, StringBuilder className, uint length);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetGUIThreadInfo(uint threadId, ref GuiThreadInfo info);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll", ExactSpelling = true, EntryPoint = "SendMessageTimeoutW")]
    private static extern nint SendMessageTimeout(
        IntPtr window, uint message, nuint wParam, nint lParam, uint flags, uint timeout, out nint result);

    [DllImport("kernel32.dll", ExactSpelling = true, EntryPoint = "GetACP")]
    private static extern uint GetAnsiCodePage();
}
