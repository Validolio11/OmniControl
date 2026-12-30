using System.Windows;
using System.Windows.Controls;
using OmniControl.App.ViewModels;

namespace OmniControl.App.Views;

/// <summary>Finds the "Scene.{Id}" template.</summary>
public sealed class SceneSelector : DataTemplateSelector
{
    public override DataTemplate? SelectTemplate(object? item, DependencyObject container)
        => item is Scene scene && container is FrameworkElement host
            ? host.TryFindResource($"Scene.{scene.Id}") as DataTemplate
            : null;
}
