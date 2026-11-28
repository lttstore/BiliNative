namespace BiliNative.App.Player;

/// <summary>The outcome of following or unfollowing the uploader.</summary>
/// <param name="text">The message.</param>
/// <param name="isFailure">The request failed.</param>
public sealed class FollowFeedback(string text, bool isFailure)
{
    public string Text { get; } = text;

    public bool IsFailure { get; } = isFailure;

    /// <summary>Set by a handler that showed the message; when none did, it goes to the player toast.</summary>
    public bool IsShown { get; set; }
}
