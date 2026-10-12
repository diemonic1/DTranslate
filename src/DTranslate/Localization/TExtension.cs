using System.Windows.Data;
using System.Windows.Markup;

namespace DTranslate.Localization;

/// <summary>
/// An interface string in XAML: <c>Text="{loc:T settings.theme}"</c>. A binding rather than a
/// fixed value, so it follows a change of the interface language.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class TExtension : MarkupExtension
{
    public TExtension()
    {
    }

    public TExtension(string key) => Key = key;

    [ConstructorArgument("key")]
    public string Key { get; set; } = "";

    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new Binding($"[{Key}]") { Source = Loc.Instance, Mode = BindingMode.OneWay }.ProvideValue(serviceProvider);
}
