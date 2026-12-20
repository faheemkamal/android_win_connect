using System.Text.Json;
using PhoneBridge.Core.Protocol;
using PhoneBridge.Core.Security;

namespace PhoneBridge.Core.Server;

/// <summary>A phone whose certificate fingerprint this PC has pinned.</summary>
public sealed record PairedPhone
{
    public required string DeviceId { get; init; }
    public required string DeviceName { get; init; }
    /// <summary>Base64 SHA-256 of the phone's certificate.</summary>
    public required string Fingerprint { get; init; }
    public string? Model { get; init; }
    public string? BluetoothName { get; init; }
    public string? LastAddress { get; init; }
    public DateTimeOffset PairedAt { get; init; } = DateTimeOffset.Now;
    public DateTimeOffset? LastSeen { get; init; }
}

public interface IPairedPhoneStore
{
    IReadOnlyList<PairedPhone> All { get; }
    PairedPhone? FindByFingerprint(byte[] fingerprint);
    PairedPhone? FindByDeviceId(string deviceId);
    void AddOrUpdate(PairedPhone phone);
    bool Remove(string deviceId);
    event Action? Changed;
}

public class InMemoryPairedPhoneStore : IPairedPhoneStore
{
    protected readonly object Gate = new();
    protected readonly List<PairedPhone> Phones = [];

    public event Action? Changed;

    public IReadOnlyList<PairedPhone> All
    {
        get { lock (Gate) return Phones.ToList(); }
    }

    public PairedPhone? FindByFingerprint(byte[] fingerprint)
    {
        lock (Gate)
        {
            return Phones.FirstOrDefault(p => TryDecode(p.Fingerprint) is { } fp && Fingerprints.Equal(fp, fingerprint));
        }
    }

    public PairedPhone? FindByDeviceId(string deviceId)
    {
        lock (Gate) return Phones.FirstOrDefault(p => p.DeviceId == deviceId);
    }

    public void AddOrUpdate(PairedPhone phone)
    {
        lock (Gate)
        {
            Phones.RemoveAll(p => p.DeviceId == phone.DeviceId);
            Phones.Add(phone);
            OnChangedLocked();
        }
        Changed?.Invoke();
    }

    public bool Remove(string deviceId)
    {
        bool removed;
        lock (Gate)
        {
            removed = Phones.RemoveAll(p => p.DeviceId == deviceId) > 0;
            if (removed) OnChangedLocked();
        }
        if (removed) Changed?.Invoke();
        return removed;
    }

    protected virtual void OnChangedLocked() { }

    private static byte[]? TryDecode(string base64)
    {
        try { return Convert.FromBase64String(base64); }
        catch (FormatException) { return null; }
    }
}

/// <summary>Paired phones persisted to a JSON file (written atomically on every change).</summary>
public sealed class JsonFilePairedPhoneStore : InMemoryPairedPhoneStore
{
    private readonly string _path;

    public JsonFilePairedPhoneStore(string path)
    {
        _path = path;
        if (File.Exists(path))
        {
            try
            {
                var phones = JsonSerializer.Deserialize<List<PairedPhone>>(File.ReadAllBytes(path), MessageSerializer.Options);
                if (phones is not null) Phones.AddRange(phones);
            }
            catch (JsonException)
            {
                // A corrupt file must not stop the app; the user can pair again.
            }
        }
    }

    protected override void OnChangedLocked()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var temp = _path + ".tmp";
        File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(Phones, MessageSerializer.Options));
        File.Move(temp, _path, overwrite: true);
    }
}
