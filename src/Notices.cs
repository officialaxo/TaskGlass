using System.Runtime.InteropServices;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace TaskGlass;

sealed record Notice(uint Id, string App, string AppId, string Title, string Body, DateTimeOffset Time);

/// <summary>Reads the notifications waiting in Windows' own notification center.</summary>
static class Notices
{
    public static List<Notice> Items = new();
    public static bool Allowed;
    public static event Action? Changed;
    static bool busy;

    public static async void Start()
    {
        try { Allowed = await UserNotificationListener.Current.RequestAccessAsync() == UserNotificationListenerAccessStatus.Allowed; }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException) { }
        await Refresh();
    }

    public static async Task Refresh()
    {
        if (!Allowed || busy) return;
        busy = true;
        try
        {
            var raw = await UserNotificationListener.Current.GetNotificationsAsync(NotificationKinds.Toast);
            // Most refreshes find nothing new, so skip reading every text again.
            if (raw.Select(n => n.Id).OrderBy(i => i).SequenceEqual(Items.Select(i => i.Id).OrderBy(i => i))) return;
            Items = raw.Select(Read).OrderByDescending(n => n.Time).ToList();
            Changed?.Invoke();
        }
        catch (COMException) { }
        finally { busy = false; }
    }

    static Notice Read(UserNotification n)
    {
        string app = "Notification", id = ""; // Windows cannot name the sender for some desktop apps.
        try { id = n.AppInfo.AppUserModelId; app = n.AppInfo.DisplayInfo.DisplayName; } catch (Exception e) when (e is COMException or NullReferenceException or NotImplementedException) { }
        var text = n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?.GetTextElements().Select(t => t.Text).Where(t => t != "").ToList() ?? new();
        return new Notice(n.Id, app, id, text.FirstOrDefault() ?? app, string.Join("\n", text.Skip(1)), n.CreationTime);
    }

    public static void Remove(uint id)
    {
        try { UserNotificationListener.Current.RemoveNotification(id); } catch (COMException) { }
        Items.RemoveAll(n => n.Id == id); Changed?.Invoke();
    }
    public static void Clear()
    {
        try { UserNotificationListener.Current.ClearNotifications(); } catch (COMException) { }
        Items.Clear(); Changed?.Invoke();
    }
}
