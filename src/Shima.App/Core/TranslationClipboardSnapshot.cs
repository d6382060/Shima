using System.Runtime.InteropServices;

namespace Shima.Core;

/// <summary>Owns temporary clipboard handles until they are restored or freed.</summary>
internal sealed class TranslationClipboardSnapshot : IDisposable
{
    private const int MaxFormats = 128;
    private const ulong MaxSnapshotBytes = 64L * 1024 * 1024;
    private const uint MoveableMemory = 0x0002;
    private const ushort Bitmap = 2;
    private const ushort MetafilePicture = 3;
    private const uint Dib = 8;
    private const ushort Palette = 9;
    private const uint EnhancedMetafile = 14;
    private const uint DibV5 = 17;
    private const uint DisplayBitmap = 0x82;
    private const uint DisplayMetafilePicture = 0x83;
    private const uint DisplayEnhancedMetafile = 0x8e;

    private static readonly uint ExcludedFromMonitoring = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint ViewerIgnore = RegisterClipboardFormat("Clipboard Viewer Ignore");
    private static readonly uint AllowHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint AllowCloud = RegisterClipboardFormat("CanUploadToCloudClipboard");

    // These formats identify an OLE data provider, not independent clipboard payloads.
    // OLE consumers can retrieve the materialized formats from the clipboard after restoration.
    private static readonly uint OleDataObject = RegisterClipboardFormat("DataObject");
    private static readonly uint OlePrivateData = RegisterClipboardFormat("Ole Private Data");
    private static readonly uint OlePersistOnFlush = RegisterClipboardFormat("OleClipboardPersistOnFlush");

    // Virtual files and embedded objects can depend on a live IDataObject and an index.
    private static readonly HashSet<uint> LiveOleFormats = new[]
    {
        "FileContents", "Embed Source", "Embedded Object", "Link Source", "OwnerLink", "ObjectLink",
    }.Select(RegisterClipboardFormat).Where(format => format != 0).ToHashSet();

    private readonly List<ClipboardItem> _items = new();
    private readonly IntPtr _owner;
    private bool _finished;
    internal uint Sequence { get; private set; }

    private TranslationClipboardSnapshot(IntPtr owner) => _owner = owner;

    internal static TranslationClipboardSnapshot? Capture(IntPtr owner)
    {
        if (owner == IntPtr.Zero || !OpenClipboard(owner)) return null;
        var snapshot = new TranslationClipboardSnapshot(owner);
        bool captured = false;
        try
        {
            if (IsSensitiveOpenClipboard()) return null;
            var formats = EnumerateOpenClipboardFormats();
            if (formats is null || formats.Any(LiveOleFormats.Contains)) return null;

            bool hasDib = formats.Contains(Dib) || formats.Contains(DibV5);
            ulong total = 0;
            foreach (uint format in formats)
            {
                if (format == OleDataObject || format == OlePrivateData || format == OlePersistOnFlush)
                    continue;

                var handle = GetClipboardData(format);
                // DIB conversion can advertise a palette that is unavailable for true-color images.
                if (handle == IntPtr.Zero && format == Palette && hasDib) continue;
                if (handle == IntPtr.Zero || !TryDuplicate(format, handle, MaxSnapshotBytes - total,
                        out var copy, out var size))
                    return null;

                snapshot._items.Add(new ClipboardItem(format, copy));
                total += size;
            }

            // A package with only OLE metadata could still have private state.
            if (formats.Count != 0 && snapshot._items.Count == 0) return null;

            // Delayed rendering can increment the sequence when GetClipboardData materializes a format.
            snapshot.Sequence = GetClipboardSequenceNumber();
            if (snapshot.Sequence == 0) return null;
            captured = true;
            return snapshot;
        }
        finally
        {
            CloseClipboard();
            if (!captured) snapshot.Dispose();
        }
    }

    /// <summary>Compares the sequence with the clipboard locked before taking ownership.</summary>
    internal bool RestoreIfCurrent(uint expectedSequence)
    {
        if (_finished || expectedSequence == 0 || !OpenClipboard(_owner)) return false;
        try
        {
            if (GetClipboardSequenceNumber() != expectedSequence) return false;
            if (!EmptyClipboard()) return false;

            bool restored = true;
            foreach (var item in _items)
            {
                if (SetClipboardData(item.Format, item.Handle) != IntPtr.Zero)
                    item.Handle = IntPtr.Zero; // Windows now owns it.
                else
                    restored = false;
            }

            Dispose();
            return restored;
        }
        finally { CloseClipboard(); }
    }

    internal static bool IsSensitiveOpenClipboard()
    {
        return IsAvailable(ExcludedFromMonitoring) || IsAvailable(ViewerIgnore)
            || DisallowsProcessing(AllowHistory) || DisallowsProcessing(AllowCloud);
    }

    private static bool IsAvailable(uint format) => format != 0 && IsClipboardFormatAvailable(format);

    private static bool DisallowsProcessing(uint format)
    {
        if (!IsAvailable(format)) return false;
        var handle = GetClipboardData(format);
        if (handle == IntPtr.Zero || GlobalSize(handle) < 4) return true;
        var memory = GlobalLock(handle);
        if (memory == IntPtr.Zero) return true;
        try { return Marshal.ReadInt32(memory) == 0; }
        finally { GlobalUnlock(handle); }
    }

    private static List<uint>? EnumerateOpenClipboardFormats()
    {
        var formats = new List<uint>();
        uint format = 0;
        while (true)
        {
            Marshal.SetLastPInvokeError(0);
            format = EnumClipboardFormats(format);
            if (format == 0) return Marshal.GetLastPInvokeError() == 0 ? formats : null;
            if (formats.Count >= MaxFormats) return null;
            formats.Add(format);
        }
    }

    private static bool TryDuplicate(uint format, IntPtr handle, ulong remaining, out IntPtr copy, out ulong size)
    {
        copy = IntPtr.Zero;
        size = 0;
        switch (format)
        {
            case Bitmap:
            case DisplayBitmap:
                if (GetObject(handle, Marshal.SizeOf<BitmapInfo>(), out var bitmap) == 0
                    || bitmap.WidthBytes <= 0 || bitmap.Height <= 0 || bitmap.Planes == 0)
                    return false;
                size = (ulong)bitmap.WidthBytes * (ulong)bitmap.Height * bitmap.Planes;
                if (size <= remaining) copy = OleDuplicateData(handle, Bitmap, MoveableMemory);
                break;
            case Palette:
                size = GetPaletteEntries(handle, 0, 0, IntPtr.Zero) * 4UL;
                if (size != 0 && size <= remaining) copy = OleDuplicateData(handle, Palette, MoveableMemory);
                break;
            case EnhancedMetafile:
            case DisplayEnhancedMetafile:
                size = GetEnhMetaFileBits(handle, 0, IntPtr.Zero);
                if (size != 0 && size <= remaining) copy = CopyEnhMetaFile(handle, null);
                break;
            case MetafilePicture:
            case DisplayMetafilePicture:
                if (GlobalSize(handle) < (nuint)Marshal.SizeOf<MetafilePictureInfo>()) return false;
                var picture = GlobalLock(handle);
                if (picture == IntPtr.Zero) return false;
                try
                {
                    var innerHandle = Marshal.PtrToStructure<MetafilePictureInfo>(picture).Metafile;
                    size = (ulong)GlobalSize(handle) + GetMetaFileBitsEx(innerHandle, 0, IntPtr.Zero);
                }
                finally { GlobalUnlock(handle); }
                if (size <= remaining)
                    copy = OleDuplicateData(handle, MetafilePicture, MoveableMemory);
                break;
            // Standard HGLOBAL formats and registered HGLOBAL formats. Storage remains opaque.
            case 1 or 4 or 5 or 6 or 7 or Dib or 10 or 11 or 12 or 13 or 15 or 16 or DibV5 or 0x81:
            case >= 0xc000 and <= 0xffff:
                size = (ulong)GlobalSize(handle);
                if (size != 0 && size <= remaining)
                    copy = OleDuplicateData(handle, (ushort)format, MoveableMemory);
                break;
        }

        return copy != IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_finished) return;
        _finished = true;
        foreach (var item in _items)
        {
            if (item.Handle == IntPtr.Zero) continue;
            switch (item.Format)
            {
                case Bitmap or DisplayBitmap or Palette:
                    DeleteObject(item.Handle);
                    break;
                case EnhancedMetafile or DisplayEnhancedMetafile:
                    DeleteEnhMetaFile(item.Handle);
                    break;
                case MetafilePicture or DisplayMetafilePicture:
                    var memory = GlobalLock(item.Handle);
                    if (memory != IntPtr.Zero)
                    {
                        try { DeleteMetaFile(Marshal.PtrToStructure<MetafilePictureInfo>(memory).Metafile); }
                        finally { GlobalUnlock(item.Handle); }
                    }
                    GlobalFree(item.Handle);
                    break;
                default:
                    GlobalFree(item.Handle);
                    break;
            }
        }
        _items.Clear();
    }

    private sealed class ClipboardItem(uint format, IntPtr handle)
    {
        internal uint Format { get; } = format;
        internal IntPtr Handle { get; set; } = handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        internal int Type;
        internal int Width;
        internal int Height;
        internal int WidthBytes;
        internal ushort Planes;
        internal ushort BitsPixel;
        internal IntPtr Bits;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MetafilePictureInfo
    {
        internal int MappingMode;
        internal int Width;
        internal int Height;
        internal IntPtr Metafile;
    }

    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")]
    private static extern bool OpenClipboard(IntPtr owner);
    [DllImport("user32.dll")]
    private static extern bool CloseClipboard();
    [DllImport("user32.dll")]
    private static extern bool EmptyClipboard();
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint format);
    [DllImport("user32.dll")]
    private static extern IntPtr SetClipboardData(uint format, IntPtr handle);
    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("kernel32.dll")]
    private static extern nuint GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr handle);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalFree(IntPtr handle);
    [DllImport("ole32.dll")]
    private static extern IntPtr OleDuplicateData(IntPtr handle, ushort format, uint flags);
    [DllImport("gdi32.dll", EntryPoint = "GetObjectW")]
    private static extern int GetObject(IntPtr handle, int bytes, out BitmapInfo bitmap);
    [DllImport("gdi32.dll")]
    private static extern uint GetPaletteEntries(IntPtr palette, uint start, uint count, IntPtr entries);
    [DllImport("gdi32.dll")]
    private static extern uint GetMetaFileBitsEx(IntPtr metafile, uint size, IntPtr data);
    [DllImport("gdi32.dll")]
    private static extern uint GetEnhMetaFileBits(IntPtr metafile, uint size, IntPtr data);
    [DllImport("gdi32.dll", EntryPoint = "CopyEnhMetaFileW", CharSet = CharSet.Unicode)]
    private static extern IntPtr CopyEnhMetaFile(IntPtr metafile, string? fileName);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteObject(IntPtr handle);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteMetaFile(IntPtr handle);
    [DllImport("gdi32.dll")]
    private static extern bool DeleteEnhMetaFile(IntPtr handle);
}
