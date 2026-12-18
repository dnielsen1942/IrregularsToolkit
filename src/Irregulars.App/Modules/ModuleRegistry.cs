using System.Reflection;
using System.Windows;
using Irregulars.Core.Infrastructure;

namespace Irregulars.App.Modules;

/// <summary>Finds every <see cref="IFeatureModule"/> in the app and caches their views.</summary>
public sealed class ModuleRegistry
{
    private readonly IServiceProvider _services;
    private readonly Dictionary<string, FrameworkElement> _views = new();

    public ModuleRegistry(IServiceProvider services)
    {
        _services = services;
        All = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => typeof(IFeatureModule).IsAssignableFrom(t) && t is { IsAbstract: false, IsInterface: false })
            .Select(t => (IFeatureModule)Activator.CreateInstance(t)!)
            .OrderBy(m => m.Order)
            .ToList();
    }

    public IReadOnlyList<IFeatureModule> All { get; }

    public FrameworkElement GetView(IFeatureModule module)
    {
        if (_views.TryGetValue(module.Id, out var v)) return v;
        try
        {
            v = module.CreateView(_services);
        }
        catch (Exception ex)
        {
            // One broken feature must not take the whole app down.
            Log.Error($"Module {module.Id} failed to load", ex);
            v = new System.Windows.Controls.TextBlock
            {
                Text = $"{module.Title} failed to load:\n{ex.Message}\n\nDetails are in the app log.",
                Margin = new Thickness(20),
                TextWrapping = TextWrapping.Wrap
            };
        }
        _views[module.Id] = v;
        return v;
    }

    /// <summary>Drop a cached view (and its view model) when a module is disabled.</summary>
    public void Release(IFeatureModule module)
    {
        if (!_views.Remove(module.Id, out var v)) return;
        if (v.DataContext is IDisposable d) d.Dispose();
    }

    public void ReleaseAll()
    {
        foreach (var m in All) Release(m);
    }
}
