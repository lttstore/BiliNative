namespace BiliNative.App.Navigation;

/// <summary>Navigation parameter wrapper. <see cref="AllowGoBack"/> mirrors the allowGoBack=1 query of the client.</summary>
public sealed record NavigationArgs(object? Parameter = null, bool AllowGoBack = false);
