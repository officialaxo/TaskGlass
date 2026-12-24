using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace TaskGlass;

sealed class AppItem
{
    public string Id = "", Name = "", Launch = "";
    public ImageSource? Icon;
    public bool Pinned, Flashing;
    public List<IntPtr> Windows = new();

    public void Open()
    {
        try { Process.Start(new ProcessStartInfo(Launch) { UseShellExecute = true }); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or FileNotFoundException or InvalidOperationException) { }
    }

    public static void Activate(IntPtr h)
    {
        if (Native.IsIconic(h)) Native.ShowWindowAsync(h, 9);
        Native.SetForegroundWindow(h);
    }
}

/// <summary>Pinned apps in taskbar order, followed by other running apps, grouped the way Windows groups them.</summary>
static class Apps
{
    public static List<AppItem> Items = new();
    public static IntPtr Active;
    public static event Action? Changed;

    static readonly Dictionary<IntPtr, (string id, string exe, long at)> cache = new();
    static readonly Dictionary<string, AppItem> known = new();
    static List<AppItem> windowsPins = new(), pins = new();
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;
    static int pinStamp = -1;
    static IApplicationResolver? resolver;

    public static void Refresh()
    {
        LoadPins();
        var fg = Native.GetForegroundWindow();
        if (Native.Pid(fg) != Environment.ProcessId) Active = fg;

        foreach (var a in known.Values) a.Windows.Clear();
        foreach (var a in pins) a.Windows.Clear();
        var list = new List<AppItem>(pins);
        foreach (var h in TaskWindows())
        {
            var (id, exe) = Identify(h);
            var item = list.Find(a => a.Id.Equals(id, StringComparison.OrdinalIgnoreCase));
            if (item == null)
            {
                if (!known.TryGetValue(id, out item)) known[id] = item = FromWindow(id, exe, h);
                list.Add(item);
            }
            item.Windows.Add(h);
        }
        foreach (var a in list) if (a.Windows.Contains(Active)) { a.Flashing = false; Badges.Seen(a); }
        foreach (var dead in cache.Keys.Where(k => !Native.IsWindow(k)).ToList()) cache.Remove(dead);
        if (Settings.Current.Order.Count > 0)
        {
            var place = new Dictionary<string, int>(Same);
            foreach (var id in Settings.Current.Order) place.TryAdd(id, place.Count);
            list = list.OrderBy(a => place.GetValueOrDefault(a.Id, int.MaxValue)).ToList(); // stable: new apps stay last
        }
        Items = list;
        Changed?.Invoke();
    }

    public static void Flash(IntPtr h)
    {
        if (h != Active && Items.Find(a => a.Windows.Contains(h)) is { } a) { a.Flashing = true; Changed?.Invoke(); }
    }

    static List<IntPtr> TaskWindows()
    {
        var list = new List<IntPtr>();
        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h)) return true;
            long ex = Native.GetWindowLong(h, -20);
            bool app = (ex & 0x40000) != 0;
            if (!app && ((ex & 0x80) != 0 || (ex & 0x08000000) != 0 || Native.GetWindow(h, 4) != 0)) return true;
            if (Native.DwmGetWindowAttribute(h, 14, out int cloaked, 4) == 0 && cloaked != 0) return true;
            if (Native.Title(h).Length == 0 || Native.Class(h) is "Progman" or "Windows.UI.Core.CoreWindow") return true;
            if (Native.Pid(h) != Environment.ProcessId) list.Add(h);
            return true;
        }, 0);
        // EnumWindows goes by z-order; handles give a steady order so buttons do not jump around.
        list.Sort((a, b) => ((long)a).CompareTo((long)b));
        return list;
    }

    static (string id, string exe) Identify(IntPtr h)
    {
        long now = Environment.TickCount64;
        if (cache.TryGetValue(h, out var c) && now - c.at < 5000) return (c.id, c.exe);
        string exe = c.exe ?? Native.ExePath(Native.Pid(h)), id = "";
        try
        {
            if (Resolver is { } r && r.GetAppIDForWindow(h, out var s, 0, 0, 0) == 0) id = s ?? "";
        }
        catch (COMException) { }
        if (id == "") id = exe != "" ? exe : "hwnd:" + h;
        cache[h] = (id, exe, now);
        return (id, exe);
    }

    static AppItem FromWindow(string id, string exe, IntPtr h)
    {
        var a = new AppItem { Id = id, Launch = exe };
        var item = ShellItem.Parse(@"shell:AppsFolder\" + id);
        if (item != null) a.Launch = @"shell:AppsFolder\" + id;
        else item = exe != "" ? ShellItem.Parse(exe) : null;
        a.Name = item != null ? ShellItem.Name(item, 0) : Native.Title(h);
        if (a.Name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) a.Name = a.Name[..^4];
        a.Icon = item != null ? ShellItem.Icon(item) : null;
        return a;
    }

    static void LoadPins()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband");
        if (key?.GetValue("Favorites") is not byte[] b) return;
        var hash = new HashCode(); hash.AddBytes(b);
        int stamp = hash.ToHashCode();
        if (stamp == pinStamp) return;
        pinStamp = stamp;

        // Each entry is one flag byte, a 4-byte length and a shell item ID list; 0xFF ends the list.
        var list = new List<AppItem>();
        for (int i = 0; i + 5 < b.Length && b[i] != 0xFF;)
        {
            int len = BitConverter.ToInt32(b, i + 1);
            if (len <= 0 || i + 5 + len > b.Length) break;
            var item = ShellItem.FromIdList(b.AsSpan(i + 5, len));
            if (item != null)
            {
                string id = "", path = ShellItem.Name(item, unchecked((int)0x80028000));
                try { if (Resolver is { } r && r.GetAppIDForShortcut(item, out var s) == 0) id = s ?? ""; } catch (COMException) { }
                if (id == "") id = path;
                bool file = path.Length > 2 && path[1] == ':';
                // Pins of store apps remember the version they were made with, which breaks after an update.
                if (!file && ShellItem.Parse(@"shell:AppsFolder\" + id) is { } current) item = current;
                if (!file || File.Exists(path))
                    list.Add(new AppItem
                    {
                        Id = id, Pinned = true, Name = Path.GetFileNameWithoutExtension(ShellItem.Name(item, 0) + ".x"),
                        Launch = file ? path : @"shell:AppsFolder\" + id, Icon = ShellItem.Icon(item)
                    });
            }
            i += 5 + len;
        }
        foreach (var a in list) if (a.Name.EndsWith(".lnk")) a.Name = a.Name[..^4];
        windowsPins = list;
        ComposePins();
    }

    static void ComposePins()
    {
        var s = Settings.Current;
        pins = windowsPins.Where(p => !s.RemovedPins.Contains(p.Id, Same)).ToList();
        foreach (var a in s.AddedPins.Where(a => !pins.Any(p => Same.Equals(p.Id, a.Id))))
            pins.Add(new AppItem { Id = a.Id, Name = a.Name, Launch = a.Launch, Pinned = true, Icon = ShellItem.Parse(a.Launch) is { } i ? ShellItem.Icon(i) : null });
    }

    public static void SetPinned(AppItem a, bool pin)
    {
        var s = Settings.Current;
        bool windowsHas = windowsPins.Any(p => Same.Equals(p.Id, a.Id));
        s.RemovedPins.RemoveAll(id => Same.Equals(id, a.Id));
        s.AddedPins.RemoveAll(p => Same.Equals(p.Id, a.Id));
        if (pin && !windowsHas) s.AddedPins.Add(new(a.Id, a.Name, a.Launch));
        if (!pin && windowsHas) s.RemovedPins.Add(a.Id);
        // Keep the icon where it is instead of letting it jump to the end.
        if (s.Order.Count == 0) s.Order = Items.Select(i => i.Id).ToList();
        s.Save(); ComposePins(); Refresh();
    }

    public static void Reorder(IEnumerable<AppItem> order)
    {
        Settings.Current.Order = order.Select(a => a.Id).ToList();
        Settings.Current.Save(); Refresh();
    }

    static IApplicationResolver? Resolver
    {
        get
        {
            if (resolver != null) return resolver;
            try { resolver = Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("660b90c8-73a9-4b58-8cae-355b7f55341b"))!) as IApplicationResolver; }
            catch (COMException) { }
            return resolver;
        }
    }
}

[ComImport, Guid("de25675a-72de-44b4-9373-05170450c140"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IApplicationResolver
{
    [PreserveSig] int GetAppIDForShortcut(IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] out string? id);
    [PreserveSig] int GetAppIDForShortcutObject(IntPtr link, IShellItem item, [MarshalAs(UnmanagedType.LPWStr)] out string? id);
    [PreserveSig] int GetAppIDForWindow(IntPtr hwnd, [MarshalAs(UnmanagedType.LPWStr)] out string? id, IntPtr a, IntPtr b, IntPtr c);
}

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItem
{
    void BindToHandler(IntPtr bc, ref Guid bhid, ref Guid iid, out IntPtr ppv);
    void GetParent(out IShellItem item);
    [PreserveSig] int GetDisplayName(int form, [MarshalAs(UnmanagedType.LPWStr)] out string? name);
}

[ComImport, Guid("7e9fb0d3-919f-4307-ab2e-9b1860310c93"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItem2
{
    void BindToHandler(); void GetParent(); void GetDisplayName(); void GetAttributes(); void Compare(); // IShellItem
    void GetPropertyStore(); void GetPropertyStoreWithCreateObject(); void GetPropertyStoreForKeys();
    void GetPropertyDescriptionList(); void Update(); void GetProperty(); void GetCLSID(); void GetFileTime(); void GetInt32();
    [PreserveSig] int GetString(in PropertyKey key, [MarshalAs(UnmanagedType.LPWStr)] out string? value);
}

[StructLayout(LayoutKind.Sequential, Pack = 4)]
readonly struct PropertyKey(string fmt, int pid) { readonly Guid fmt = new(fmt); readonly int pid = pid; }

[ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellItemImageFactory
{
    [StructLayout(LayoutKind.Sequential)] public struct SIZE { public int W, H; }
    [PreserveSig] int GetImage(SIZE size, int flags, out IntPtr bitmap);
}

static class ShellItem
{
    [DllImport("shell32", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr bc, in Guid iid, out IShellItem? item);
    [DllImport("shell32")] static extern int SHCreateItemFromIDList(IntPtr pidl, in Guid iid, out IShellItem? item);
    static readonly Guid Iid = typeof(IShellItem).GUID;

    public static IShellItem? Parse(string path) => SHCreateItemFromParsingName(path, 0, Iid, out var i) == 0 ? i : null;

    public static IShellItem? FromIdList(ReadOnlySpan<byte> data)
    {
        var p = Marshal.AllocCoTaskMem(data.Length + 2);
        try
        {
            Marshal.Copy(data.ToArray(), 0, p, data.Length);
            Marshal.WriteInt16(p, data.Length, 0);
            return SHCreateItemFromIDList(p, Iid, out var i) == 0 ? i : null;
        }
        finally { Marshal.FreeCoTaskMem(p); }
    }

    public static string Name(IShellItem i, int form) => i.GetDisplayName(form, out var s) == 0 ? s ?? "" : "";

    static readonly PropertyKey SmallLogo = new("86d40b4d-9069-443c-819a-2a54090dccec", 2);
    static readonly PropertyKey InstallPath = new("9f4c2855-9f79-4b39-a8d0-e1d42de1d5f3", 15);

    public static ImageSource? Icon(IShellItem i)
    {
        if (StoreIcon(i) is { } store) return store;
        // Icons without a large version come back tiny inside a frame, so step down until one fills its square.
        BitmapSource? best = null;
        foreach (int size in new[] { 96, 48, 32 })
        {
            if (Image(i, size) is not { } img) continue;
            best = img;
            if (Fill(img) >= 0.7) return img;
        }
        return best;
    }

    /// <summary>Store apps ship plain icons next to the ones Windows puts on a coloured tile.</summary>
    static ImageSource? StoreIcon(IShellItem i)
    {
        try
        {
            var i2 = (IShellItem2)i;
            if (i2.GetString(SmallLogo, out var logo) != 0 || i2.GetString(InstallPath, out var root) != 0 || logo == null || root == null) return null;
            var full = Path.Combine(root, logo);
            string dir = Path.GetDirectoryName(full)!, name = Path.GetFileNameWithoutExtension(full);
            var files = Directory.EnumerateFiles(dir, name + "*.png")
                .Where(f => !f.Contains("contrast", StringComparison.OrdinalIgnoreCase) && !f.Contains("lightunplated", StringComparison.OrdinalIgnoreCase)).ToList();
            var file = files.Where(f => f.Contains("unplated", StringComparison.OrdinalIgnoreCase)).OrderBy(f => Size(f) < 96).ThenBy(f => Math.Abs(Size(f) - 96)).FirstOrDefault()
                ?? files.OrderByDescending(f => new FileInfo(f).Length).FirstOrDefault();
            if (file == null) return null;
            var b = new BitmapImage();
            b.BeginInit(); b.CacheOption = BitmapCacheOption.OnLoad; b.UriSource = new Uri(file); b.EndInit(); b.Freeze();
            return Trim(b);
        }
        catch (Exception e) when (e is InvalidCastException or IOException or UnauthorizedAccessException or COMException or ArgumentException or NotSupportedException) { return null; }
    }

    static int Size(string f)
    {
        int at = f.LastIndexOf("targetsize-", StringComparison.OrdinalIgnoreCase);
        return at >= 0 && int.TryParse(new string(f[(at + 11)..].TakeWhile(char.IsDigit).ToArray()), out int n) ? n : 0;
    }

    /// <summary>Cuts away empty space so every icon looks the same size on the bar.</summary>
    static BitmapSource Trim(BitmapSource b)
    {
        int w = b.PixelWidth, h = b.PixelHeight, l = w, t = h, r = -1, m = -1;
        var px = new byte[w * h * 4];
        new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
                if (px[(y * w + x) * 4 + 3] > 24) { l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); m = Math.Max(m, y); }
        if (r < 0 || Math.Max(r - l, m - t) > 0.85 * Math.Max(w, h)) return b;
        var c = new CroppedBitmap(b, new Int32Rect(l, t, r - l + 1, m - t + 1)); c.Freeze();
        return c;
    }

    /// <summary>How much of the square the icon covers, ignoring any thin frame at the very edge.</summary>
    static double Fill(BitmapSource b)
    {
        int w = b.PixelWidth, h = b.PixelHeight, lo = int.MaxValue, hi = -1;
        var px = new byte[w * h * 4];
        new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
        for (int y = 3; y < h - 3; y++)
            for (int x = 3; x < w - 3; x++)
                if (px[(y * w + x) * 4 + 3] > 40) { lo = Math.Min(lo, Math.Min(x, y)); hi = Math.Max(hi, Math.Max(x, y)); }
        return hi < 0 ? 0 : (hi - lo + 1.0) / Math.Max(w, h);
    }

    static BitmapSource? Image(IShellItem i, int size)
    {
        if (((IShellItemImageFactory)i).GetImage(new() { W = size, H = size }, 0x4, out var bmp) != 0) return null;
        try
        {
            var src = Imaging.CreateBitmapSourceFromHBitmap(bmp, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            src.Freeze();
            return src;
        }
        finally { Native.DeleteObject(bmp); }
    }
}
