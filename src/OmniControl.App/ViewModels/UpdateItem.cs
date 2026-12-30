using OmniControl.Core.Models;

namespace OmniControl.App.ViewModels;

public enum UpdateStage { Ready, Working, Done, Failed }

/// <summary>A driver or program that can be updated, with the progress of its own installation.</summary>
public sealed class UpdateItem(AvailableUpdateInfo info) : Observable
{
    public AvailableUpdateInfo Info { get; } = info;
    public string Title => Info.Title;
    public string Description => Info.Description;
    public bool CanInstall => Info.CanAutoInstall && Stage is UpdateStage.Ready or UpdateStage.Failed;

    private bool _isSelected = info.CanAutoInstall;
    public bool IsSelected { get => _isSelected; set { _isSelected = value; Changed(); } }

    public UpdateStage Stage { get; private set; }
    public double Percent { get; private set; }
    public string Status { get; private set; } = info.CanAutoInstall ? $"{info.Source}  {info.SizeText}".Trim() : info.Version;

    public void Show(UpdateStage stage, string status, double percent = 0)
    {
        (Stage, Status, Percent) = (stage, status, percent);
        Changed(string.Empty);
    }
}
