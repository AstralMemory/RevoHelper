using System.Collections;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;

namespace RevoHelper.App.Controls;

/// <summary>
/// One row of a settings page: a title, the control it belongs to at the right (the content), and, when set, an icon
/// before the title, a question mark with a longer explanation, a grey note, and something across the full width below
/// such as a slider. A screen reader reads the title with the control.
/// </summary>
public sealed class SettingRow : ContentControl
{
    public static readonly DependencyProperty TitleProperty = Text(nameof(Title));
    public static readonly DependencyProperty NoteProperty = Text(nameof(Note));
    public static readonly DependencyProperty HelpProperty = Text(nameof(Help));
    public static readonly DependencyProperty IconProperty = Part(nameof(Icon));
    public static readonly DependencyProperty BelowProperty = Part(nameof(Below));

    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Note { get => (string?)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }
    public string? Help { get => (string?)GetValue(HelpProperty); set => SetValue(HelpProperty, value); }
    public object? Icon { get => GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public object? Below { get => GetValue(BelowProperty); set => SetValue(BelowProperty, value); }

    private static DependencyProperty Text(string name) => DependencyProperty.Register(
        name, typeof(string), typeof(SettingRow), new PropertyMetadata(null));

    private static DependencyProperty Part(string name) => DependencyProperty.Register(
        name, typeof(object), typeof(SettingRow), new PropertyMetadata(null, OnPartChanged));

    // Logical children, like the content: they get the row's data and names before the row is ever drawn.
    private static void OnPartChanged(DependencyObject element, DependencyPropertyChangedEventArgs change)
    {
        var row = (SettingRow)element;
        if (change.OldValue is not null) row.RemoveLogicalChild(change.OldValue);
        if (change.NewValue is not null) row.AddLogicalChild(change.NewValue);
    }

    protected override IEnumerator LogicalChildren
    {
        get
        {
            var children = new List<object>();
            if (Icon is not null) children.Add(Icon);
            if (Content is not null) children.Add(Content);
            if (Below is not null) children.Add(Below);
            return children.GetEnumerator();
        }
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is Control control && BindingOperations.GetBindingBase(control, AutomationProperties.NameProperty) is null &&
            string.IsNullOrEmpty(AutomationProperties.GetName(control)))
            BindingOperations.SetBinding(control, AutomationProperties.NameProperty, new Binding(nameof(Title)) { Source = this, TargetNullValue = "" });
    }
}
