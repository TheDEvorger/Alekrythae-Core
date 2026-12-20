using System.ComponentModel;
using System.Runtime.InteropServices;

namespace CoreRuntimeIntegrationTests;

internal sealed record ProcessRecord(uint Id, uint Parent, string Name);

internal static class ProcessTree
{
    internal static ProcessRecord[] Descendants(int root)
    {
        nint snapshot = CreateToolhelp32Snapshot(2, 0);
        if (snapshot == -1) throw new Win32Exception(Marshal.GetLastWin32Error());
        try
        {
            var all = new List<ProcessRecord>();
            var entry = new Entry { Size = (uint)Marshal.SizeOf<Entry>(), Name = "" };
            if (!Process32FirstW(snapshot, ref entry)) throw new Win32Exception(Marshal.GetLastWin32Error());
            do { all.Add(new ProcessRecord(entry.Id, entry.Parent, entry.Name)); }
            while (Process32NextW(snapshot, ref entry));
            var ids = new HashSet<uint> { (uint)root };
            int before;
            do
            {
                before = ids.Count;
                foreach (var process in all)
                    if (ids.Contains(process.Parent)) ids.Add(process.Id);
            } while (ids.Count != before);
            return all.Where(p => ids.Contains(p.Id) && p.Id != root).ToArray();
        }
        finally { CloseHandle(snapshot); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        internal uint Size, Usage, Id;
        internal nuint Heap;
        internal uint Module, Threads, Parent;
        internal int Priority;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string Name;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern nint CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32FirstW(nint snapshot, ref Entry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Process32NextW(nint snapshot, ref Entry entry);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(nint handle);
}
