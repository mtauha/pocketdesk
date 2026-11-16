using Connector.Core.Auth;

namespace Connector.Core.Tests.Auth;

public class PairingServiceTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Happy_path_moves_through_every_state()
    {
        var pairing = new PairingService(new ManualTimeProvider(T0));
        var token = pairing.Begin();

        Assert.Equal(PairingState.WaitingForPhone, pairing.State(token));
        Assert.Equal(PairingState.AwaitingConfirmation, pairing.Request(token, "my-phone"));
        Assert.True(pairing.Confirm(token));
        Assert.Equal(PairingState.Confirmed, pairing.State(token));
        Assert.True(pairing.Complete(token));
        Assert.Equal(PairingState.Completed, pairing.State(token));
        Assert.Equal(PairingState.Completed, pairing.Request(token, "again"));
        Assert.False(pairing.Complete(token));
    }

    [Fact]
    public void Second_phone_presenting_the_same_token_does_not_retrigger_confirmation()
    {
        var pairing = new PairingService(new ManualTimeProvider(T0));
        var token = pairing.Begin();
        var asks = 0;
        pairing.ConfirmationRequested += _ => asks++;

        pairing.Request(token, "my-phone");
        var second = pairing.Request(token, "intruder");

        Assert.Equal(1, asks);
        Assert.Equal(PairingState.AwaitingConfirmation, second);
        Assert.Equal("my-phone", pairing.Device(token));
    }

    [Fact]
    public void Starting_a_new_pairing_invalidates_the_old_token()
    {
        var pairing = new PairingService(new ManualTimeProvider(T0));
        var old = pairing.Begin();

        pairing.Begin();

        Assert.Equal(PairingState.Expired, pairing.State(old));
    }

    [Fact]
    public void Cannot_confirm_before_the_phone_asks_or_complete_before_confirmation()
    {
        var pairing = new PairingService(new ManualTimeProvider(T0));
        var token = pairing.Begin();

        Assert.False(pairing.Confirm(token));
        pairing.Request(token, "my-phone");
        Assert.False(pairing.Complete(token));
    }

    [Fact]
    public void Cancel_expires_the_token()
    {
        var pairing = new PairingService(new ManualTimeProvider(T0));
        var token = pairing.Begin();

        pairing.Cancel();

        Assert.Equal(PairingState.Expired, pairing.Request(token, "my-phone"));
    }
}
