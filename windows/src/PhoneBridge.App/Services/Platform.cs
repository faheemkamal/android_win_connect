using System.Media;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using PhoneBridge.App.Infrastructure;
using PhoneBridge.Core.Util;

namespace PhoneBridge.App.Services;

/// <summary>Loops the ringtone while a call is ringing.</summary>
public sealed class Ringer : IDisposable
{
    private SoundPlayer? _player;

    public bool IsRinging => _player is not null;

    public void Start()
    {
        if (_player is not null) return;
        string path = Path.Combine(AppPaths.AppDirectory, "Assets", "ring.wav");
        if (!File.Exists(path)) return;
        try
        {
            _player = new SoundPlayer(path);
            _player.PlayLooping();
        }
        catch (Exception)
        {
            _player = null;
        }
    }

    public void Stop()
    {
        _player?.Stop();
        _player?.Dispose();
        _player = null;
    }

    public void Dispose() => Stop();
}

/// <summary>Start with Windows: the package's startup task when installed, the Run key otherwise.</summary>
public static class StartupRegistration
{
    private const string TaskId = "PhoneBridgeStartup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "PhoneBridge";

    public static async Task<bool> IsEnabledAsync()
    {
        if (PackageInfo.HasIdentity)
        {
            var task = await Windows.ApplicationModel.StartupTask.GetAsync(TaskId);
            return task.State is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
        }
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    /// <returns>The resulting state (the user or policy can block the startup task).</returns>
    public static async Task<bool> SetEnabledAsync(bool enabled)
    {
        if (PackageInfo.HasIdentity)
        {
            var task = await Windows.ApplicationModel.StartupTask.GetAsync(TaskId);
            if (enabled)
            {
                var state = await task.RequestEnableAsync();
                return state is Windows.ApplicationModel.StartupTaskState.Enabled or Windows.ApplicationModel.StartupTaskState.EnabledByPolicy;
            }
            task.Disable();
            return false;
        }
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) key.SetValue(ValueName, $"\"{Environment.ProcessPath}\" --minimized");
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
        return enabled;
    }

    /// <summary>True when Windows started the app at sign-in.</summary>
    public static bool LaunchedAtStartup(string[] args)
    {
        if (args.Contains("--minimized", StringComparer.OrdinalIgnoreCase)) return true;
        if (!PackageInfo.HasIdentity) return false;
        try
        {
            var activation = Windows.ApplicationModel.AppInstance.GetActivatedEventArgs();
            return activation?.Kind == Windows.ApplicationModel.Activation.ActivationKind.StartupTask;
        }
        catch
        {
            return false;
        }
    }
}

/// <summary>
/// Mutes this PC's default communications microphone. Fallback for muting a call when Windows'
/// call control is unavailable (Windows 10) but the call audio runs through the PC.
/// </summary>
public static class MicrophoneMute
{
    public static bool TrySet(bool mute, ILog log)
    {
        try
        {
            var enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(DataFlowCapture, RoleCommunications, out var device));
            var iid = typeof(IAudioEndpointVolume).GUID;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsctxAll, IntPtr.Zero, out var volumeObject));
            var volume = (IAudioEndpointVolume)volumeObject;
            var context = Guid.Empty;
            Marshal.ThrowExceptionForHR(volume.SetMute(mute, ref context));
            return true;
        }
        catch (Exception e)
        {
            log.Warn("Microphone mute failed", e);
            return false;
        }
    }

    private const int DataFlowCapture = 1;
    private const int RoleCommunications = 2;
    private const int ClsctxAll = 0x17;

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorComObject;

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float levelDb, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float levelDb);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float levelDb, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float levelDb);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }
}
