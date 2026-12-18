using System.Windows;

namespace Irregulars.App.Modules;

/// <summary>
/// A feature page in the app. To add a feature: create a folder under Features/, add a class
/// implementing this interface plus a View (and ViewModel). The registry finds it automatically,
/// gives it a nav entry, and lets users switch it on and off in Settings.
/// </summary>
public interface IFeatureModule
{
    /// <summary>Stable id used in settings. Never change it once released.</summary>
    string Id { get; }

    string Title { get; }

    /// <summary>Two- or three-letter code shown in the nav rail (e.g. "MN" for Mining).</summary>
    string Code { get; }

    string Description { get; }

    /// <summary>Nav order; lower first.</summary>
    int Order { get; }

    /// <summary>False for core pages (Settings) that can't be hidden.</summary>
    bool CanDisable => true;

    /// <summary>Build the page. Called lazily the first time it's opened, and again after re-enabling.</summary>
    FrameworkElement CreateView(IServiceProvider services);
}

/// <summary>
/// Base for modules: View + ViewModel resolved through DI, which keeps each module to a few lines.
/// </summary>
public abstract class FeatureModule<TView, TViewModel> : IFeatureModule
    where TView : FrameworkElement, new()
    where TViewModel : class
{
    public abstract string Id { get; }
    public abstract string Title { get; }
    public abstract string Code { get; }
    public abstract string Description { get; }
    public abstract int Order { get; }
    public virtual bool CanDisable => true;

    public FrameworkElement CreateView(IServiceProvider services)
    {
        var vm = Microsoft.Extensions.DependencyInjection.ActivatorUtilities.CreateInstance<TViewModel>(services);
        // Views are cached while the module is enabled; ModuleRegistry.Release disposes the VM.
        return new TView { DataContext = vm };
    }
}
