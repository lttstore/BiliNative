namespace BiliNative.App.Player;

/// <summary>The notice of a quality switch shown at the bottom left of the video.</summary>
/// <param name="Text">The message, up to where the quality is named.</param>
/// <param name="Quality">Display name of the quality, drawn in the theme colour after the text; null for none.</param>
/// <param name="Lasting">Stays until the next notice instead of fading by itself.</param>
public sealed record QualityNotice(string Text, string? Quality, bool Lasting = false);
