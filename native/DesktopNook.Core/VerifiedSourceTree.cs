using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace DesktopNook.Core;

// A checksum identifies bytes, not their owner. Bind each entry to its volume,
// file ID and resolved path, then pin its directory chain while deleting it.
internal sealed class VerifiedSourceTree
{
    private const uint ReadAttributes = 0x80, DeleteAccess = 0x10000, GenericRead = 0x80000000;
    private const uint OpenReparsePoint = 0x00200000, BackupSemantics = 0x02000000;
    private readonly string _root, _resolvedRoot;
    private readonly Dictionary<string, FileId> _identities = new(StringComparer.Ordinal);
    private readonly bool _directory;

    internal VerifiedSourceTree(string root, IReadOnlyDictionary<string, string> snapshot, bool requireDirectPath = false)
    {
        _root = Path.GetFullPath(root);
        _directory = snapshot[""].StartsWith("directory:", StringComparison.Ordinal);
        using (var handle = Open(_root, ReadAttributes, 7))
        {
            Read(handle, _directory, out var id); _identities.Add("", id);
            _resolvedRoot = FinalPath(handle);
            if (requireDirectPath && !_resolvedRoot.Equals(@"\\?\" + Path.TrimEndingDirectorySeparator(_root), StringComparison.OrdinalIgnoreCase))
                throw Changed();
        }
        foreach (var entry in snapshot.Where(entry => entry.Key.Length != 0))
        {
            using var handle = Open(PathFor(entry.Key), ReadAttributes, 7);
            Read(handle, entry.Value.StartsWith("directory:", StringComparison.Ordinal), out var id);
            if (!FinalPath(handle).Equals(ExpectedPath(entry.Key), StringComparison.OrdinalIgnoreCase)) throw Changed();
            _identities.Add(entry.Key, id);
        }
    }

    internal Lease OpenForDeletion(string relative, bool directory)
    {
        var handles = new List<SafeFileHandle>();
        try
        {
            string[] parts = relative.Length == 0 ? [] : relative.Split('/');
            for (int depth = 0; depth <= parts.Length; depth++)
            {
                bool terminal = depth == parts.Length;
                string key = depth == 0 ? "" : string.Join('/', parts.Take(depth));
                bool isDirectory = !terminal || directory;
                uint access = terminal ? DeleteAccess | (isDirectory ? ReadAttributes : GenericRead) : ReadAttributes;
                // Ancestor handles deny rename/deletion. The file handle also
                // denies writes, retaining the final checksum through deletion.
                var handle = Open(PathFor(key), access, terminal && !directory ? 1u : 3u);
                handles.Add(handle);
                Read(handle, isDirectory, out var actual);
                if (!_identities.TryGetValue(key, out var expected) || actual != expected ||
                    !FinalPath(handle).Equals(ExpectedPath(key), StringComparison.OrdinalIgnoreCase)) throw Changed();
            }
            return new Lease(handles);
        }
        catch { for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose(); throw; }
    }

    private string PathFor(string relative) => relative.Length == 0 ? _root : Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
    private string ExpectedPath(string relative) => relative.Length == 0 ? _resolvedRoot : _resolvedRoot.TrimEnd('\\') + "\\" + relative.Replace('/', '\\');
    private static IOException Changed() => new("迁移源对象或父路径已改变，已保留副本及未清理的内容。");

    private static SafeFileHandle Open(string path, uint access, uint sharing)
    {
        var handle = CreateFile(path, access, sharing, 0, 3, OpenReparsePoint | BackupSemantics, 0);
        if (!handle.IsInvalid) return handle;
        int error = Marshal.GetLastWin32Error(); handle.Dispose();
        throw new IOException("无法安全锁定迁移源路径，内容已保留。", new Win32Exception(error));
    }
    private static void Read(SafeFileHandle handle, bool directory, out FileId id)
    {
        if (!GetAttributes(handle, 9, out var info, 8) || !GetIdentity(handle, 18, out id, 24))
            throw new IOException("文件系统未提供可信的迁移源标识，内容已保留。", new Win32Exception(Marshal.GetLastWin32Error()));
        if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0 ||
            ((info.Attributes & (uint)FileAttributes.Directory) != 0) != directory) throw Changed();
        if (id.Low == 0 && id.High == 0) throw new IOException("文件系统未提供可验证的源对象身份，不执行源清理。");
    }
    private static string FinalPath(SafeFileHandle handle)
    {
        var text = new StringBuilder(512);
        uint size = GetFinalPathNameByHandle(handle, text, (uint)text.Capacity, 0);
        if (size >= text.Capacity && size < int.MaxValue)
        { text = new StringBuilder(checked((int)size + 1)); size = GetFinalPathNameByHandle(handle, text, (uint)text.Capacity, 0); }
        if (size == 0 || size >= text.Capacity)
            throw new IOException("无法核对迁移源的实际路径，内容已保留。", new Win32Exception(Marshal.GetLastWin32Error()));
        return Path.TrimEndingDirectorySeparator(text.ToString());
    }

    internal sealed class Lease(List<SafeFileHandle> handles) : IDisposable
    {
        internal void Delete()
        {
            int remove = 1;
            if (!SetFileInformationByHandle(handles[^1], 4, ref remove, 4))
                throw new IOException("迁移源未移除，副本及未清理内容已保留。", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        public void Dispose() { for (int i = handles.Count - 1; i >= 0; i--) handles[i].Dispose(); }
    }
    [StructLayout(LayoutKind.Sequential)] private record struct FileId(ulong Volume, ulong Low, ulong High);
    [StructLayout(LayoutKind.Sequential)] private struct AttributeInfo { public uint Attributes, ReparseTag; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFile(string path, uint access, uint share, nint security, uint creation, uint flags, nint template);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)] private static extern bool GetAttributes(SafeFileHandle handle, int kind, out AttributeInfo info, uint size);
    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)] private static extern bool GetIdentity(SafeFileHandle handle, int kind, out FileId info, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder text, uint size, uint flags);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int kind, ref int info, uint size);
}
