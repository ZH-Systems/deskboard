using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace ZatchBridge;
public sealed class NotificationCapture
{
    private UserNotificationListener? listener;
    private readonly HashSet<string> seen=new();
    private bool seeded;
    public bool Enabled { get; private set; }
    public string RestoreAccess()
    {
        try
        {
            listener=UserNotificationListener.Current;
            var access=listener.GetAccessStatus();
            Enabled=access==UserNotificationListenerAccessStatus.Allowed;
            seeded=false;
            seen.Clear();
            return Enabled?"Notification access granted":$"Notification access: {access}";
        }
        catch(Exception ex){Enabled=false;return $"Notification access unavailable ({ex.GetType().Name}). Install the MSIX package.";}
    }
    public async Task<string> RequestAccessAsync()
    {
        try
        {
            listener=UserNotificationListener.Current;
            var access=await listener.RequestAccessAsync();
            Enabled=access==UserNotificationListenerAccessStatus.Allowed;
            seeded=false;
            seen.Clear();
            return Enabled?"Notification access granted":$"Notification access: {access}";
        }
        catch(Exception ex){Enabled=false;return $"Notification access unavailable ({ex.GetType().Name}). Install the MSIX package.";}
    }
    public async Task<int> PollAsync(Config c,Func<Dictionary<string,object?>,Task> forward)
    {
        if(!Enabled||!c.ForwardNotifications||listener==null)return 0;
        if(listener.GetAccessStatus()!=UserNotificationListenerAccessStatus.Allowed){Enabled=false;return 0;}
        var active=await listener.GetNotificationsAsync(NotificationKinds.Toast);
        var current=new HashSet<string>();
        int count=0;
        foreach(var n in active.OrderBy(x=>x.CreationTime))
        {
            string id=$"{n.Id:x}-{n.CreationTime.ToUnixTimeMilliseconds():x}";
            current.Add(id);
            if(!seeded||seen.Contains(id))continue;
            try
            {
                string app=n.AppInfo.DisplayInfo.DisplayName, aumid=n.AppInfo.AppUserModelId;
                if(!c.AllowedApps.Any(a=>!string.IsNullOrWhiteSpace(a)&&(app.Contains(a,StringComparison.OrdinalIgnoreCase)||aumid.Contains(a,StringComparison.OrdinalIgnoreCase))))continue;
                var binding=n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                if(binding==null)continue;
                var texts=binding.GetTextElements().Select(t=>t.Text).Where(t=>!string.IsNullOrWhiteSpace(t)).ToArray();
                string title=texts.FirstOrDefault()??"New notification", body=string.Join(" • ",texts.Skip(1));
                if(c.RequiredKeywords.Length>0 && !c.RequiredKeywords.Any(k=>!string.IsNullOrWhiteSpace(k)&&(title.Contains(k,StringComparison.OrdinalIgnoreCase)||body.Contains(k,StringComparison.OrdinalIgnoreCase))))continue;
                await forward(new(){["id"]=id,["app"]=Limit(app,48),["title"]=c.IncludeMessageBody?Limit(title,128):"New notification",["body"]=c.IncludeMessageBody?Limit(body,360):"",["ts"]=n.CreationTime.ToUnixTimeSeconds()});
                count++;
            }
            catch(InvalidOperationException){ /* Toast disappeared while reading it. */ }
        }
        seen.Clear();seen.UnionWith(current);seeded=true;
        return count;
    }
    private static string Limit(string s,int size)=>s.Length<=size?s:s[..size];
}
