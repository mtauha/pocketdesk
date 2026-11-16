namespace Connector.Core.Auth;

public enum PairingState { WaitingForPhone, AwaitingConfirmation, Confirmed, Denied, Completed, Expired }

public sealed record PairingRequest(string Token, string DeviceLabel, DateTimeOffset RequestedAt);

/// <summary>
/// One pairing at a time (SPEC › auth › Pairing): the laptop issues a one-time token (5 min) shown as a QR code;
/// the phone presents it; the laptop owner must confirm the device; only then may the phone register a passkey.
/// </summary>
public sealed class PairingService(TimeProvider time)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly Lock _gate = new();
    private string? _token;
    private DateTimeOffset _expires;
    private PairingState _state;
    private string? _device;

    /// <summary>Raised (on a worker thread) when a phone presents the current token. The laptop UI must confirm or deny.</summary>
    public event Action<PairingRequest>? ConfirmationRequested;

    /// <summary>Starts a new pairing, cancelling any previous one. Returns the token for the QR code.</summary>
    public string Begin()
    {
        lock (_gate)
        {
            _token = Base64Url.NewToken();
            _expires = time.GetUtcNow() + Lifetime;
            _state = PairingState.WaitingForPhone;
            _device = null;
            return _token;
        }
    }

    public void Cancel()
    {
        lock (_gate) { _token = null; }
    }

    /// <summary>Phone presents the token. Valid only once, while waiting.</summary>
    public PairingState Request(string token, string deviceLabel)
    {
        PairingRequest? raise = null;
        PairingState result;
        lock (_gate)
        {
            result = StateLocked(token);
            if (result == PairingState.WaitingForPhone)
            {
                _state = result = PairingState.AwaitingConfirmation;
                _device = deviceLabel;
                raise = new PairingRequest(token, deviceLabel, time.GetUtcNow());
            }
        }
        if (raise is not null) ConfirmationRequested?.Invoke(raise);
        return result;
    }

    public bool Confirm(string token) => Decide(token, PairingState.Confirmed);

    public bool Deny(string token) => Decide(token, PairingState.Denied);

    public PairingState State(string token)
    {
        lock (_gate) return StateLocked(token);
    }

    public string? Device(string token)
    {
        lock (_gate) return StateLocked(token) is PairingState.Expired ? null : _device;
    }

    /// <summary>Marks the pairing finished after a passkey is registered. It then reports Completed and can't be used again.</summary>
    public bool Complete(string token)
    {
        lock (_gate)
        {
            if (StateLocked(token) != PairingState.Confirmed) return false;
            _state = PairingState.Completed;
            return true;
        }
    }

    private bool Decide(string token, PairingState decision)
    {
        lock (_gate)
        {
            if (StateLocked(token) != PairingState.AwaitingConfirmation) return false;
            _state = decision;
            return true;
        }
    }

    private PairingState StateLocked(string token)
    {
        if (_token is null || !string.Equals(token, _token, StringComparison.Ordinal)) return PairingState.Expired;
        if (_state == PairingState.Completed) return PairingState.Completed;
        return time.GetUtcNow() >= _expires ? PairingState.Expired : _state;
    }
}
