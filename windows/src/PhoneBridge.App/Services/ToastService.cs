using System.Security.Cryptography;
using System.Text;
using Microsoft.Toolkit.Uwp.Notifications;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.Services;

/// <summary>What the user clicked in a toast. Button arguments use key "b", the toast body "t".</summary>
public sealed record ToastActivation(string Action, IReadOnlyDictionary<string, string> Args, string? ReplyText)
{
    public string? Get(string key) => Args.TryGetValue(key, out var v) ? v : null;
}

/// <summary>Windows toasts for SMS, phone notifications and missed calls, with inline reply.</summary>
public sealed class ToastService
{
    private readonly ILog _log;

    public ToastService(ILog log)
    {
        _log = log;
    }

    public event Action<ToastActivation>? Activated;

    public void Initialize()
    {
        try
        {
            ToastNotificationManagerCompat.OnActivated += e =>
            {
                var args = ToastArguments.Parse(e.Argument);
                var dict = args.ToDictionary(kv => kv.Key, kv => kv.Value);
                string action = dict.TryGetValue("b", out var b) ? b : dict.TryGetValue("t", out var t) ? t : "open";
                string? reply = e.UserInput.TryGetValue("reply", out var value) ? value as string : null;
                Ui.Post(() => Activated?.Invoke(new ToastActivation(action, dict, reply)));
            };
        }
        catch (Exception e)
        {
            _log.Warn("Toast notifications are unavailable", e);
        }
    }

    public void ShowSms(SmsReceived sms)
    {
        string address = sms.Message.Address ?? "";
        Show(new ToastContentBuilder()
                .AddArgument("t", "openThread")
                .AddArgument("address", address)
                .AddArgument("threadId", sms.Message.ThreadId.ToString())
                .AddText(sms.Name ?? (address.Length > 0 ? address : "New message"))
                .AddText(sms.Message.Body ?? "")
                .AddInputTextBox("reply", placeHolderContent: "Type a reply")
                .AddButton(new ToastButton().SetContent("Send")
                    .AddArgument("b", "smsReply").AddArgument("address", address).SetTextBoxId("reply").SetBackgroundActivation()),
            group: "sms", tag: "sms:" + address);
    }

    public void ShowNotification(PhoneNotification n, string? iconPath)
    {
        var builder = new ToastContentBuilder()
            .AddArgument("t", "notifications")
            .AddArgument("key", n.Key)
            .AddText(string.IsNullOrWhiteSpace(n.Title) ? n.AppName : n.Title)
            .AddText(n.Text ?? "")
            .AddAttributionText(n.AppName);
        if (iconPath is not null) builder.AddAppLogoOverride(new Uri(iconPath));

        var reply = n.Actions.FirstOrDefault(a => a.IsReply);
        if (reply is not null)
        {
            builder.AddInputTextBox("reply", placeHolderContent: "Reply");
            builder.AddButton(new ToastButton().SetContent("Send")
                .AddArgument("b", "notifReply").AddArgument("key", n.Key).AddArgument("index", reply.Index.ToString())
                .SetTextBoxId("reply").SetBackgroundActivation());
        }
        foreach (var action in n.Actions.Where(a => !a.IsReply).Take(reply is null ? 2 : 1))
        {
            builder.AddButton(new ToastButton().SetContent(action.Title)
                .AddArgument("b", "notifAction").AddArgument("key", n.Key).AddArgument("index", action.Index.ToString())
                .SetBackgroundActivation());
        }
        if (n.Clearable)
        {
            builder.AddButton(new ToastButton().SetContent("Dismiss")
                .AddArgument("b", "notifDismiss").AddArgument("key", n.Key).SetBackgroundActivation());
        }
        Show(builder, group: "notif", tag: n.Key);
    }

    public void ShowMissedCall(string? number, string? name)
    {
        var builder = new ToastContentBuilder()
            .AddArgument("t", "calls")
            .AddText("Missed call")
            .AddText(name ?? number ?? "Unknown caller");
        if (!string.IsNullOrEmpty(number))
        {
            builder.AddButton(new ToastButton().SetContent("Call back").AddArgument("b", "callBack").AddArgument("number", number));
            builder.AddButton(new ToastButton().SetContent("Message").AddArgument("b", "message").AddArgument("number", number));
        }
        Show(builder, group: "calls", tag: "missed:" + number);
    }

    public void ShowInfo(string title, string text, string click = "open") =>
        Show(new ToastContentBuilder().AddArgument("t", click).AddText(title).AddText(text), group: "info", tag: title);

    public void Remove(string group, string tag)
    {
        try { ToastNotificationManagerCompat.History.Remove(ShortTag(tag), group); }
        catch (Exception e) { _log.Debug($"Could not remove toast: {e.Message}"); }
    }

    private void Show(ToastContentBuilder builder, string group, string tag)
    {
        try
        {
            builder.Show(toast =>
            {
                toast.Group = group;
                toast.Tag = ShortTag(tag);
            });
        }
        catch (Exception e)
        {
            _log.Warn("Could not show a toast", e);
        }
    }

    /// <summary>Toast tags are limited to 64 characters; notification keys are often longer.</summary>
    private static string ShortTag(string value) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(value)))[..20];
}
