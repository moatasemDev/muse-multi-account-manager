using System.Collections.ObjectModel;
using System.ComponentModel;
using MuseMultiAccount.Core;

namespace MuseMultiAccount.ViewModels;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise(string property) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public sealed class TabViewModel(BrowserTabState state) : Observable
{
    public BrowserTabState State { get; } = state;
    public string Id => State.Id;
    private bool _isLoaded;
    public bool IsLoaded { get => _isLoaded; set { _isLoaded = value; Raise(nameof(IsLoaded)); } }
    public string Title
    {
        get => State.Title;
        set { State.Title = value; Raise(nameof(Title)); Raise(nameof(DisplayTitle)); }
    }
    public string Url
    {
        get => State.Url;
        set { State.Url = value; Raise(nameof(Url)); }
    }
    public bool Pinned => State.Pinned;
    private bool _isMuted;
    public bool IsMuted { get => _isMuted; set { _isMuted = value; Raise(nameof(IsMuted)); Raise(nameof(DisplayTitle)); } }
    public string DisplayTitle => (State.Pinned ? "📌 " : "") + (_isMuted ? "🔇 " : "") + State.Title;
    public void Refresh() { Raise(nameof(Title)); Raise(nameof(Url)); Raise(nameof(Pinned)); Raise(nameof(DisplayTitle)); }
}

public sealed class WorkspaceViewModel(Workspace workspace) : Observable
{
    public Workspace Workspace { get; } = workspace;
    public string Id => Workspace.Id;
    public ObservableCollection<TabViewModel> Tabs { get; } = new();
    public string Name
    {
        get => Workspace.Name;
        set { Workspace.Name = value; Raise(nameof(Name)); }
    }
    public string Color => Workspace.Color;
    public string Icon => Workspace.Icon;
    public void Refresh() { Raise(nameof(Name)); Raise(nameof(Color)); Raise(nameof(Icon)); }
    public TabViewModel? FindTab(string id) => Tabs.FirstOrDefault(t => t.Id == id);
}

public sealed class MainViewModel
{
    public ObservableCollection<WorkspaceViewModel> Workspaces { get; } = new();

    public WorkspaceViewModel Add(Workspace workspace)
    {
        var vm = new WorkspaceViewModel(workspace);
        foreach (var tab in workspace.Tabs) vm.Tabs.Add(new TabViewModel(tab));
        Workspaces.Add(vm);
        return vm;
    }

    public void Load(IEnumerable<Workspace> workspaces)
    {
        Workspaces.Clear();
        foreach (var workspace in workspaces.Where(w => w.IsOpen)) Add(workspace);
    }

    public WorkspaceViewModel? Find(string id) => Workspaces.FirstOrDefault(w => w.Id == id);
}

public sealed class DownloadViewModel : Observable
{
    public required string FileName { get; init; }
    public required string FilePath { get; init; }
    public required string WorkspaceName { get; init; }
    private string _status = "Downloading...";
    public string Status { get => _status; set { _status = value; Raise(nameof(Status)); } }
    private double _progress;
    public double Progress { get => _progress; set { _progress = value; Raise(nameof(Progress)); } }
}
