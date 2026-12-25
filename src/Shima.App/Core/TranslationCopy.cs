using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Shima.Interop;

namespace Shima.Core;

// Fallback for custom text views. The backup is opaque and never becomes translation input.
internal static class TranslationCopy
{
    private static readonly uint[] LineCopyFormats = new[] {
        "MSDEVLineSelect", "VisualStudioEditorOperationsLineCutCopyClipboardTag",
        "Borland IDE Block Type"
    }.Select(RegisterClipboardFormat).Where(f => f != 0).ToArray();
    private static readonly uint EditorMetadata = RegisterClipboardFormat("vscode-editor-data");
    private static readonly uint ChromiumMetadata = RegisterClipboardFormat("Chromium Web Custom MIME Data Format");
    private static uint _ignoredSequence;
    private static uint _copyingPid;
    internal static bool Active => _copyingPid != 0;

    internal static bool SuppressNotification(uint sequence)
    {
        if (sequence != 0 && sequence == _ignoredSequence) return true;
        if (!Active) return false;
        NativeMethods.GetWindowThreadProcessId(GetClipboardOwner(), out var pid);
        return pid == _copyingPid || pid == Environment.ProcessId;
    }

    internal static IntPtr FocusedWindow(IntPtr foreground)
    {
        if (foreground == IntPtr.Zero || NativeMethods.GetForegroundWindow() != foreground) return 0;
        var info = new GuiInfo { Size = (uint)Marshal.SizeOf<GuiInfo>() };
        var tid = NativeMethods.GetWindowThreadProcessId(foreground, out _);
        return tid!=0 && GetGUIThreadInfo(tid,ref info) && info.Active == foreground &&
            info.MenuOwner==0 && info.MoveSize==0 ? info.Focus : IntPtr.Zero;
    }

    private static string ClassName(IntPtr handle)
    {
        char[] buffer = new char[128];
        return new string(buffer,0,NativeMethods.GetClassName(handle, buffer, buffer.Length));
    }

    internal static bool IsCustomEditor(IntPtr hwnd)
    {
        var name=ClassName(hwnd);
        return name.StartsWith("Qt",StringComparison.Ordinal) || name.StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal)
            || name.StartsWith("SunAwt",StringComparison.Ordinal);
    }

    internal static async Task<(string Text,string Source,string? Error)> ReadAsync(
        IntPtr foreground,IntPtr focus,CancellationToken token)
    {
        if (Active || FocusedWindow(foreground)!=focus) return NoSelection();
        NativeMethods.GetWindowThreadProcessId(foreground,out var pid);
        NativeMethods.GetWindowThreadProcessId(focus,out var controlPid);
        if (pid==0 || pid!=controlPid) return NoSelection();
        var windowClass=ClassName(foreground);
        var editClass=ClassName(focus);
        if (editClass.Contains("Edit",StringComparison.OrdinalIgnoreCase) &&
            (NativeMethods.GetWindowLongPtr(focus,NativeMethods.GWL_STYLE).ToInt64() & 0x20)!=0)
            return NoSelection();
        string app;
        try { using var p=Process.GetProcessById((int)pid); app=p.ProcessName.ToLowerInvariant(); }
        catch { return NoSelection(); }
        // Ctrl+C can interrupt a running command. HBuilderX copies the entire current line with Ctrl+C.
        var useInsert = app is "hbuilderx" or "windowsterminal" or "putty" or "mintty" or "wezterm-gui"
            || windowClass is "ConsoleWindowClass" or "CASCADIA_HOSTING_WINDOW_CLASS";
        if (app is "keepass" or "keepassxc" or "1password" or "bitwarden" or "credentialuibroker"
            || windowClass is "Progman" or "WorkerW" or "Shell_TrayWnd" or "TscShellContainerClass") return NoSelection();

        var wait=Stopwatch.StartNew();
        while (BusyKeys())
        {
            if (wait.ElapsedMilliseconds>1500 || FocusedWindow(foreground)!=focus) return NoSelection();
            await Task.Delay(18,token);
        }
        token.ThrowIfCancellationRequested();
        if (Active || FocusedWindow(foreground)!=focus) return NoSelection();
        using var host=new HwndSource(new HwndSourceParameters("Shima.SelectionCopy"){
            ParentWindow=new IntPtr(-3),WindowStyle=0 });
        _copyingPid=pid;
        try
        {
            using var backup=TranslationClipboardSnapshot.Capture(host.Handle);
            if (backup==null) return Block("剪贴板正忙、受保护或无法完整备份，已取消取词。");
            token.ThrowIfCancellationRequested();
            if (BusyKeys() || FocusedWindow(foreground)!=focus || GetClipboardSequenceNumber()!=backup.Sequence)
                return NoSelection();

            ushort key=useInsert?(ushort)0x2D:(ushort)0x43;
            uint flags=useInsert?1u:0u;
            var input=new[]{NativeMethods.INPUT.Key(0x11,0),NativeMethods.INPUT.Key(key,flags),
                NativeMethods.INPUT.Key(key,flags|2),NativeMethods.INPUT.Key(0x11,2)};
            if(NativeMethods.SendInput(4,input,Marshal.SizeOf<NativeMethods.INPUT>())!=4) return NoSelection();

            // Once we've sent Copy, finish the restore even if the caller is cancelled.
            uint copied=0;
            bool restored=false;
            bool changedFocus=false;
            string? text=null;
            try
            {
                wait.Restart();
                while(wait.ElapsedMilliseconds<850)
                {
                    await Task.Delay(15);
                    changedFocus |= FocusedWindow(foreground)!=focus;
                    if (GetClipboardSequenceNumber()==backup.Sequence || !OpenClipboard(host.Handle)) continue;
                    try
                    {
                        NativeMethods.GetWindowThreadProcessId(GetClipboardOwner(),out var writer);
                        if(writer!=pid || GetClipboardSequenceNumber()==backup.Sequence) break;
                        copied=GetClipboardSequenceNumber();
                        if (!changedFocus && !token.IsCancellationRequested &&
                            !TranslationClipboardSnapshot.IsSensitiveOpenClipboard() &&
                            !LineCopyFormats.Any(IsClipboardFormatAvailable) && !IsClipboardFormatAvailable(15) &&
                            !IsWholeLineCopy())
                            text=ReadText(13,TranslationCapture.TextLimit+1);
                    }
                    finally
                    {
                        if(copied!=0) copied=GetClipboardSequenceNumber();
                        CloseClipboard();
                    }
                    break;
                }
            }
            finally
            {
                if (copied!=0)
                {
                    for(int i=0;i<18 && GetClipboardSequenceNumber()==copied;i++)
                    {
                        if (backup.RestoreIfCurrent(copied))
                        {
                            _ignoredSequence=GetClipboardSequenceNumber();
                            restored=true;
                            break;
                        }
                        await Task.Delay(16);
                    }
                }
            }
            token.ThrowIfCancellationRequested();
            if(copied!=0 && !restored)
                return Block("剪贴板已变化或未能恢复，已取消翻译。");
            if(changedFocus || FocusedWindow(foreground)!=focus || string.IsNullOrWhiteSpace(text))return NoSelection();
            if(text.Length>TranslationCapture.TextLimit)return Block("请选中不超过 3000 个字符的文本。");
            return (text.Trim(),"selection",null);
        }
        finally { _copyingPid=0; }
    }

    private static bool IsWholeLineCopy()
    {
        // Electron stores editor metadata in a length-prefixed UTF-16 custom format map.
        // A no-selection copy in VS Code produces the entire line plus this marker.
        if (ChromiumMetadata!=0 && IsClipboardFormatAvailable(ChromiumMetadata))
        {
            var data=GetClipboardData(ChromiumMetadata);
            var bytes=GlobalSize(data);
            if(bytes<2 || bytes>256*1024)return true;
            var address=GlobalLock(data);
            if(address==0)return true;
            try
            {
                var entries=Marshal.PtrToStringUni(address,(int)bytes/2);
                if(entries.Contains("vscode-editor-data",StringComparison.Ordinal))
                    return !entries.Contains("\"isFromEmptySelection\":false",StringComparison.Ordinal) ||
                        entries.Contains("\"isFromEmptySelection\":true",StringComparison.Ordinal);
            }
            finally { GlobalUnlock(data); }
        }
        if (EditorMetadata==0 || !IsClipboardFormatAvailable(EditorMetadata)) return false;
        var handle=GetClipboardData(EditorMetadata);
        var size=GlobalSize(handle);
        if (size<2 || size>65536) return true;
        var ptr=GlobalLock(handle);
        if (ptr==0) return true;
        try
        {
            var json=Marshal.ReadByte(ptr,1)==0?Marshal.PtrToStringUni(ptr,(int)size/2):Marshal.PtrToStringUTF8(ptr,(int)size);
            using var doc=System.Text.Json.JsonDocument.Parse(json.TrimEnd('\0'));
            return doc.RootElement.TryGetProperty("isFromEmptySelection",out var empty) && empty.GetBoolean();
        }
        catch {return true;}
        finally { GlobalUnlock(handle); }
    }

    private static string? ReadText(uint format,int max)
    {
        if(!IsClipboardFormatAvailable(format))return null;
        var handle=GetClipboardData(format);
        int length=(int)Math.Min((nuint)max,GlobalSize(handle)/2);
        if(length==0)return null;
        var p=GlobalLock(handle);
        if(p==0)return null;
        try
        {
            int n=0;
            while(n<length && Marshal.ReadInt16(p,n*2)!=0)n++;
            if(n==length && n<max)return null;
            return Marshal.PtrToStringUni(p,n);
        }
        finally {GlobalUnlock(handle);}
    }

    private static bool BusyKeys() => GetAsyncKeyState(0x12)<0 || GetAsyncKeyState(0x11)<0 ||
        GetAsyncKeyState(0x10)<0 || GetAsyncKeyState(0x5B)<0 || GetAsyncKeyState(0x5C)<0 ||
        GetAsyncKeyState(0x43)<0 || GetAsyncKeyState(0x2D)<0 || GetAsyncKeyState(1)<0;
    private static (string,string,string?) NoSelection() => Block("未能获取选区，请先选中文字再试。");
    private static (string,string,string?) Block(string reason) => ("","blocked",reason);

    [StructLayout(LayoutKind.Sequential)]
    private struct GuiInfo {
        public uint Size,Flags;
        public IntPtr Active,Focus,Capture,MenuOwner,MoveSize,Caret;
        public int Left,Top,Right,Bottom;
    }
    [DllImport("user32.dll")] private static extern bool GetGUIThreadInfo(uint thread,ref GuiInfo info);
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string format);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
}
