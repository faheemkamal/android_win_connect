using PhoneBridge.Core.Security;

namespace PhoneBridge.Core.Server;

/// <summary>
/// A pairing waiting for the PC user's decision. The UI shows <see cref="FormattedCode"/>, which the
/// phone shows too, and calls <see cref="Accept"/> or <see cref="Reject"/>.
/// </summary>
public sealed class PairingRequest
{
    private readonly TaskCompletionSource<bool> _decision = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal PairingRequest(string phoneName, string? phoneModel, string code)
    {
        PhoneName = phoneName;
        PhoneModel = phoneModel;
        Code = code;
    }

    public string PhoneName { get; }
    public string? PhoneModel { get; }
    public string Code { get; }
    public string FormattedCode => PairingMath.FormatCode(Code);

    public Task<bool> Decision => _decision.Task;

    /// <summary>Raised when the pairing ends without success: the phone cancelled, timed out or disconnected.</summary>
    public event Action<string>? Cancelled;

    /// <summary>Raised when both sides accepted and the phone is now paired.</summary>
    public event Action? Completed;

    public void Accept() => _decision.TrySetResult(true);
    public void Reject() => _decision.TrySetResult(false);

    internal void Cancel(string reason)
    {
        _decision.TrySetResult(false);
        Cancelled?.Invoke(reason);
    }

    internal void Complete() => Completed?.Invoke();
}
