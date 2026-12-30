using System.Windows.Media;

namespace OmniControl.App.ViewModels;

/// <summary>One full-window view. Its layout is the "Scene.{Id}" template in Views/Scenes.xaml.</summary>
public sealed class Scene(string id, string name, Geometry icon, string keywords)
{
    public string Id { get; } = id;
    public string Name { get; } = name;
    public Geometry Icon { get; } = icon;

    /// <summary>Extra search words, such as the names of connected devices.</summary>
    public string Found { get; set; } = string.Empty;

    public bool Matches(string query)
        => query.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .All(word => $"{Name} {keywords} {Found}".Contains(word, StringComparison.CurrentCultureIgnoreCase));
}
