using System.Collections.ObjectModel;
using System.ComponentModel;
using MuseMultiAccount.Core;

namespace MuseMultiAccount.ViewModels;

public sealed class TabViewModel(string id, string name) : INotifyPropertyChanged
{
    private string _name = name;
    private bool _isLoaded;

    public string Id { get; } = id;

    public string Name
    {
        get => _name;
        set { _name = value; Raise(nameof(Name)); }
    }

    /// <summary>True while this account has a browser running.</summary>
    public bool IsLoaded
    {
        get => _isLoaded;
        set { _isLoaded = value; Raise(nameof(IsLoaded)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Raise(string property) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(property));
}

public sealed class MainViewModel
{
    public ObservableCollection<TabViewModel> Tabs { get; } = new();

    public void Load(IEnumerable<MuseAccount> accounts)
    {
        Tabs.Clear();
        foreach (var account in accounts.Where(a => a.IsOpen))
            Tabs.Add(new TabViewModel(account.Id, account.Name));
    }

    public TabViewModel? Find(string id) => Tabs.FirstOrDefault(t => t.Id == id);
}
