using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace BiliNative.App.Controls;

/// <summary>
/// Shows the hand pointer over clickable elements, like the official client's web UI (<c>cursor: pointer</c>).
/// Set <c>controls:HandCursor.IsEnabled="True"</c> on an element or in a style; a disabled control shows the arrow.
/// </summary>
public static class HandCursor
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled", typeof(bool), typeof(HandCursor), new PropertyMetadata(false, OnIsEnabledChanged));

    // UIElement.ProtectedCursor is the only way to set an element's pointer shape and is protected; it is reached
    // through reflection so plain elements and templated controls need no subclass.
    private static readonly PropertyInfo? CursorProperty = typeof(UIElement).GetProperty(
        "ProtectedCursor", BindingFlags.Instance | BindingFlags.NonPublic);

    public static bool GetIsEnabled(UIElement element) => (bool)element.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(UIElement element, bool value) => element.SetValue(IsEnabledProperty, value);

    /// <summary>Gives an element created in code the hand pointer.</summary>
    public static T Apply<T>(T element)
        where T : UIElement
    {
        SetIsEnabled(element, true);
        return element;
    }

    /// <summary>Sets the pointer shape shown over <paramref name="element"/>; null restores the inherited one.</summary>
    [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicProperties, typeof(UIElement))]
    internal static void SetCursor(UIElement element, InputCursor? cursor) => CursorProperty?.SetValue(element, cursor);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not UIElement element)
        {
            return;
        }
        if (element is Control control)
        {
            control.IsEnabledChanged -= OnControlIsEnabledChanged;
            if ((bool)e.NewValue)
            {
                control.IsEnabledChanged += OnControlIsEnabledChanged;
            }
        }
        Update(element);
    }

    private static void OnControlIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => Update((UIElement)sender);

    private static void Update(UIElement element)
    {
        InputCursor? cursor = null;
        if (GetIsEnabled(element))
        {
            var enabled = element is not Control control || control.IsEnabled;
            cursor = InputSystemCursor.Create(enabled ? InputSystemCursorShape.Hand : InputSystemCursorShape.Arrow);
        }
        SetCursor(element, cursor);
    }
}
