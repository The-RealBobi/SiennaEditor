using Avalonia.Controls;

namespace SiennaEditor;

public sealed class FieldKindLabel : TextBlock
{
    // Match canonical kind identifiers; translation only affects presentation.
    public static readonly Avalonia.StyledProperty<string?> KindProperty =
        Avalonia.AvaloniaProperty.Register<FieldKindLabel, string?>(nameof(Kind));

    private IDisposable? textBinding;

    public string? Kind { get => GetValue(KindProperty); set => SetValue(KindProperty, value); }

    protected override void OnPropertyChanged(Avalonia.AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != KindProperty) return;
        string? key = Kind switch
        {
            "Int" or "Signed" => "Ui.SignedInteger",
            "Unsigned" => "Ui.UnsignedInteger",
            "String" => "Ui.String",
            "Float" => "Ui.Float",
            "Double" => "Ui.Double",
            "Raw" or "Opaque" => "Ui.Raw",
            "Hash32" => "Ui.Hash32",
            "Hash64" => "Ui.Hash64",
            "Boolean" => "Ui.Boolean",
            "Vector" => "Ui.Vector",
            "Reference16" => "Ui.Reference16",
            "Reference32" => "Ui.Reference32",
            "Array" => "Ui.Array",
            "Structure" => "Ui.Structure",
            _ => null
        };
        textBinding?.Dispose();
        textBinding = key is null ? null : BindText(this, TextProperty, key);
        if (key is null) Text = Kind;
    }
}
