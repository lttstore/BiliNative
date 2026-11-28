using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace BiliNative.App.Player.Controls;

/// <summary>
/// Comment box: text input, emote button and 「发布」, which is dimmed while the input is empty or a comment is being
/// sent. The emote button opens the emote panel, whose emotes go into the text at the caret.
/// </summary>
internal sealed partial class CommentComposer : UserControl
{
    private static readonly string[] s_placeholders =
    [
        "评论千万条，等你发一条",
        "宫廷玉液酒，评论走一走",
    ];

    private CommentComposer? _mirror;
    private bool _isSending;
    private Flyout? _emoteFlyout;

    public CommentComposer()
    {
        InitializeComponent();
        RotatePlaceholder();
    }

    /// <summary>Raised with the trimmed, non-empty text when 「发布」 is clicked.</summary>
    public event Action<string>? PublishRequested;

    public string Text
    {
        get => Input.Text;
        set
        {
            if (Input.Text != value)
            {
                Input.Text = value;
                // Text that arrives from outside leaves the caret behind it, where an emote is expected to go.
                Input.SelectionStart = value.Length;
            }
        }
    }

    /// <summary>A comment is being sent: 「发布」 is disabled until it is answered.</summary>
    public bool IsSending
    {
        get => _isSending;
        set
        {
            _isSending = value;
            UpdatePublishButton();
            if (_mirror is { } mirror && mirror._isSending != value)
            {
                mirror.IsSending = value;
            }
        }
    }

    /// <summary>Keeps the text, placeholder and sending state of two boxes that stand for the same input identical.</summary>
    public void Mirror(CommentComposer other)
    {
        _mirror = other;
        other._mirror = this;
        other.Input.PlaceholderText = Input.PlaceholderText;
    }

    /// <summary>Picks another placeholder line at random.</summary>
    public void RotatePlaceholder() => SetPlaceholder(s_placeholders[Random.Shared.Next(s_placeholders.Length)]);

    public void SetPlaceholder(string text)
    {
        Input.PlaceholderText = text;
        if (_mirror is { } mirror)
        {
            mirror.Input.PlaceholderText = text;
        }
    }

    /// <summary>Moves keyboard focus into the input.</summary>
    public void FocusInput() => Input.Focus(FocusState.Programmatic);

    /// <summary>Puts <paramref name="text"/> in place of the selection, or at the caret, and moves the caret behind it.</summary>
    private void InsertText(string text)
    {
        var value = Input.Text;
        var start = Math.Clamp(Input.SelectionStart, 0, value.Length);
        var length = Math.Clamp(Input.SelectionLength, 0, value.Length - start);
        Input.Text = value.Remove(start, length).Insert(start, text);
        Input.SelectionStart = start + text.Length;
        Input.SelectionLength = 0;
    }

    private void OnEmoteClick(object sender, RoutedEventArgs e)
    {
        if (_emoteFlyout is null)
        {
            var panel = new EmotePanel();
            panel.EmoteChosen += InsertText;
            _emoteFlyout = new Flyout
            {
                Content = panel,
                Placement = FlyoutPlacementMode.TopEdgeAlignedLeft,
                FlyoutPresenterStyle = (Style)Resources["EmotePanelPresenterStyle"],
                // The input keeps the focus and its caret while emotes are picked.
                AllowFocusOnInteraction = false,
            };
            _emoteFlyout.Opening += (_, _) => panel.Load();
        }
        _emoteFlyout.ShowAt(EmoteButton);
    }

    private void UpdatePublishButton()
    {
        PublishButton.IsEnabled = !_isSending;
        PublishButton.Opacity = _isSending || string.IsNullOrWhiteSpace(Input.Text) ? 0.5 : 1;
    }

    private void OnInputTextChanged(object sender, TextChangedEventArgs e)
    {
        UpdatePublishButton();
        if (_mirror is { } mirror)
        {
            mirror.Text = Input.Text;
        }
    }

    private void OnPublishClick(object sender, RoutedEventArgs e)
    {
        var text = Input.Text.Trim();
        if (text.Length > 0 && !_isSending)
        {
            PublishRequested?.Invoke(text);
        }
    }
}
