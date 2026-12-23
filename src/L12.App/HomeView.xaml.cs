using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;

namespace L12.App;

public partial class HomeView : UserControl, INotifyPropertyChanged
{
    private IShellHost? _host;

    public ObservableCollection<RecentEntry> Recents { get; } = new();
    public bool HasRecents => Recents.Count > 0;

    public event PropertyChangedEventHandler? PropertyChanged;

    public HomeView()
    {
        InitializeComponent();
        DataContext = this;
        VersionText.Text = AppInfo.VersionLine;
    }

    public void Configure(IShellHost host, IEnumerable<RecentEntry> recents)
    {
        _host = host;
        Recents.Clear();
        foreach (var r in recents)
        {
            Recents.Add(r);
            _ = r.RefreshLastModifiedAsync();   // never throws: a failed read shows as —
        }
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(HasRecents)));
    }

    private void L12_Click(object sender, RoutedEventArgs e) => _host?.ShowDevice(DeviceKind.L12);
    private void R24_Click(object sender, RoutedEventArgs e) => _host?.ShowDevice(DeviceKind.R24);

    private void Recent_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.Tag is string path && !string.IsNullOrEmpty(path))
            _host?.OpenProject(path);
    }
}
