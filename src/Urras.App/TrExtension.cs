using Avalonia.Markup.Xaml;
using Urras.Core.Localization;

namespace Urras.App;

// A text from the language file in a window's layout: Header="{l:Tr MENU.FILE}"
public sealed class TrExtension : MarkupExtension
{
    public TrExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        return Tr.T(Key);
    }
}
