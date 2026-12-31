using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using PulseLab.Core;

namespace PulseLab.App;

/// <summary>Binding source for XAML <c>{loc:T nav.system}</c>: re-evaluates every bound string on refresh.</summary>
public sealed class LocBinder : INotifyPropertyChanged
{
    public static LocBinder Instance { get; } = new();

    public string this[string key] => Loc.T(key);

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Refresh() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
}

/// <summary>XAML markup extension: <c>Text="{loc:T nav.system}"</c> binds to the active catalog.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class TExtension : MarkupExtension
{
    public TExtension()
    {
    }

    public TExtension(string key)
    {
        Key = key;
    }

    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]")
        {
            Source = LocBinder.Instance,
            Mode = BindingMode.OneWay,
        };
        return binding.ProvideValue(serviceProvider);
    }
}
