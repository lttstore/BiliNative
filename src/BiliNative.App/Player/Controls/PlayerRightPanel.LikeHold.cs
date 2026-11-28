using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using DispatcherQueueTimer = Microsoft.UI.Dispatching.DispatcherQueueTimer;
using VirtualKey = Windows.System.VirtualKey;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// The like button's press gesture. The icon is pressed in the moment the button (or the like key) goes down. A
/// release before <see cref="HoldThreshold"/> is a like click. Held longer, the one-key triple charges for
/// <see cref="ChargeDuration"/>: a release during the charge cancels it without liking, a completed charge
/// requests the triple.
/// </summary>
public sealed partial class PlayerRightPanel
{
    // Together 800 ms, the long-press length of the official client.
    private static readonly TimeSpan HoldThreshold = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan ChargeDuration = TimeSpan.FromMilliseconds(550);

    /// <summary>Time between the bursts of the like, coin and favorite icons of a triple.</summary>
    private static readonly TimeSpan TripleStagger = TimeSpan.FromMilliseconds(60);

    private enum HoldPhase
    {
        Idle,
        Pressed,
        Charging,
    }

    private DispatcherQueueTimer _holdTimer = null!;
    private HoldPhase _holdPhase;

    /// <summary>The key holding the gesture; null while the pointer holds it.</summary>
    private VirtualKey? _holdKey;

    /// <summary>A release before the charge likes (the button and Q); the triple-only key does nothing then.</summary>
    private bool _holdTapLikes;
    private ToolbarActionEffect.Charge? _charge;

    /// <summary>The like icon is still pressed in, so its feedback starts at the release.</summary>
    private bool _likeIconPressed;

    /// <summary>The like button was held until the triple charge completed.</summary>
    public event EventHandler? TripleRequested;

    private void InitializeLikeHold()
    {
        _holdTimer = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _holdTimer.IsRepeating = false;
        _holdTimer.Tick += (_, _) => OnHoldTimer();
        // The button marks its pointer events handled, and captures the pointer while it is pressed.
        LikeButton.AddHandler(PointerPressedEvent, new PointerEventHandler(OnLikePointerPressed), true);
        LikeButton.AddHandler(PointerReleasedEvent, new PointerEventHandler(OnLikePointerReleased), true);
        LikeButton.AddHandler(PointerCanceledEvent, new PointerEventHandler((_, _) => EndHold(commit: false)), true);
        // Capture also ends with an ordinary release; queued, this runs after the release has been handled.
        LikeButton.AddHandler(
            PointerCaptureLostEvent,
            new PointerEventHandler((_, _) => DispatcherQueue.TryEnqueue(() =>
            {
                if (_holdKey is null)
                {
                    EndHold(commit: false);
                }
            })),
            true);
        Unloaded += (_, _) => EndHold(commit: false);
    }

    private void OnLikePointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(LikeButton);
        if (point.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse || point.Properties.IsLeftButtonPressed)
        {
            BeginHold(key: null, tapLikes: true);
        }
    }

    private void OnLikePointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_holdKey is not null)
        {
            return;
        }
        // As with any button, letting go outside takes the press back.
        var position = e.GetCurrentPoint(LikeButton).Position;
        var inside = position.X >= 0 && position.Y >= 0 && position.X <= LikeButton.ActualWidth && position.Y <= LikeButton.ActualHeight;
        EndHold(commit: inside);
    }

    /// <summary>The like key (Q) or the triple key (R) went down.</summary>
    /// <param name="tapLikes">A short press likes; false for the key that only triples.</param>
    public void BeginLikeKeyHold(VirtualKey key, bool tapLikes) => BeginHold(key, tapLikes);

    /// <summary>A key went up; ends the gesture when it is the one holding it.</summary>
    public void EndLikeKeyHold(VirtualKey key)
    {
        if (_holdKey == key)
        {
            EndHold(commit: true);
        }
    }

    private void BeginHold(VirtualKey? key, bool tapLikes)
    {
        if (_holdPhase != HoldPhase.Idle || ViewModel?.Detail is null)
        {
            return;
        }
        _holdPhase = HoldPhase.Pressed;
        _holdKey = key;
        _holdTapLikes = tapLikes;
        _likeIconPressed = true;
        ToolbarActionEffect.Press(LikeButton);
        _holdTimer.Interval = HoldThreshold;
        _holdTimer.Start();
    }

    private void OnHoldTimer()
    {
        switch (_holdPhase)
        {
            case HoldPhase.Pressed when StillHeld():
                _holdPhase = HoldPhase.Charging;
                _charge = ToolbarActionEffect.StartCharge(LikeButton, [CoinButton, FavoriteButton], ChargeDuration);
                _holdTimer.Interval = ChargeDuration;
                _holdTimer.Start();
                break;
            case HoldPhase.Charging when StillHeld():
                _holdPhase = HoldPhase.Idle;
                _charge?.Complete();
                _charge = null;
                TripleRequested?.Invoke(this, EventArgs.Empty);
                ReleaseLikeIcon();
                break;
            default:
                EndHold(commit: false);
                break;
        }
    }

    /// <summary>
    /// A key release never arrives when the window lost the keyboard meanwhile, so a key hold counts only while
    /// the key is physically down and this window is in front. A pointer hold ends through its own events.
    /// </summary>
    private bool StillHeld()
    {
        if (_holdKey is not { } key)
        {
            return true;
        }
        var window = XamlRoot?.ContentIslandEnvironment is { } environment
            ? Microsoft.UI.Win32Interop.GetWindowFromWindowId(environment.AppWindowId)
            : (nint)0;
        return (NativeMethods.GetAsyncKeyState((int)key) & 0x8000) != 0 && NativeMethods.GetForegroundWindow() == window;
    }

    private void EndHold(bool commit)
    {
        var phase = _holdPhase;
        if (phase == HoldPhase.Idle)
        {
            return;
        }
        _holdPhase = HoldPhase.Idle;
        _holdTimer.Stop();
        _charge?.Cancel();
        _charge = null;
        if (phase == HoldPhase.Pressed && commit && _holdTapLikes)
        {
            LikeRequested?.Invoke(this, EventArgs.Empty);
        }
        ReleaseLikeIcon();
    }

    /// <summary>Lets the icon go back to rest unless a feedback animation has taken it over.</summary>
    private void ReleaseLikeIcon()
    {
        if (_likeIconPressed)
        {
            _likeIconPressed = false;
            ToolbarActionEffect.Release(LikeButton);
        }
    }

    private void OnToolbarFeedback(PlayerToolbarItem item)
    {
        var like = item == PlayerToolbarItem.Like;
        var button = item switch
        {
            PlayerToolbarItem.Like => LikeButton,
            PlayerToolbarItem.Coin => CoinButton,
            _ => FavoriteButton,
        };
        ToolbarActionEffect.Play(button, burst: like, pressed: like && TakeLikeIcon());
    }

    /// <summary>All three icons burst, one after the other.</summary>
    private void OnTripleFeedback()
    {
        ToolbarActionEffect.Play(LikeButton, burst: true, pressed: TakeLikeIcon());
        ToolbarActionEffect.Play(CoinButton, burst: true, delay: TripleStagger);
        ToolbarActionEffect.Play(FavoriteButton, burst: true, delay: TripleStagger * 2);
    }

    private bool TakeLikeIcon()
    {
        var pressed = _likeIconPressed;
        _likeIconPressed = false;
        return pressed;
    }
}
