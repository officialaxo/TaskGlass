using System.IO;
using System.Runtime.InteropServices;

namespace TaskGlass;

/// <summary>Files an app opened lately, from the same list Windows shows when you right-click it.</summary>
static class Recent
{
    [ComImport, Guid("3c594f9f-9f30-47a1-979a-c9e83d3d0a06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IApplicationDocumentLists
    {
        [PreserveSig] int SetAppID([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int GetList(int type, uint max, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? list);
    }
    [ComImport, Guid("92ca9dcd-5622-4bba-a805-5e9f541bd8c9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IObjectArray
    {
        [PreserveSig] int GetCount(out uint n);
        [PreserveSig] int GetAt(uint i, in Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object? item);
    }

    public static List<(string name, string path)> Files(string appId, int max)
    {
        var list = new List<(string, string)>();
        try
        {
            var docs = (IApplicationDocumentLists)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("86bec222-30f2-47e0-9f25-60d11cd75c28"))!)!;
            if (docs.SetAppID(appId) != 0 || docs.GetList(0, 20, typeof(IObjectArray).GUID, out var o) != 0 || o is not IObjectArray items) return list;
            items.GetCount(out uint n);
            for (uint i = 0; i < n && list.Count < max; i++)
            {
                if (items.GetAt(i, typeof(IShellItem).GUID, out var x) != 0 || x is not IShellItem item) continue;
                string path = ShellItem.Name(item, unchecked((int)0x80058000));
                // Skip files that are gone; leave network paths alone, since checking them can hang.
                if (path == "" || !path.StartsWith(@"\\") && !File.Exists(path) && !Directory.Exists(path)) continue;
                list.Add((ShellItem.Name(item, 0), path));
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException) { }
        return list;
    }
}
