using System.Windows;
using R24.Core;

namespace L12.App;

public partial class R24NewProjectDialog : Window
{
    public string ProjectName => NameBox.Text;

    /// <summary>Chosen sample rate in Hz (44100/48000) — the R24's two rates.</summary>
    public int SampleRateHz => RateBox.SelectedIndex == 1 ? 48000 : 44100;

    public R24NewProjectDialog(string initialName = "", bool showFormat = false, string okText = "作成")
    {
        InitializeComponent();
        OkBtn.Content = okText;
        NameBox.Text = initialName;
        if (!showFormat)
        {
            FormatSection.Visibility = Visibility.Collapsed; // SizeToContent shrinks the window to match
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); Validate(); };
    }

    private void NameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => Validate();

    private bool Validate()
    {
        var error = R24Project.ValidateProjectName(NameBox.Text);
        ErrorText.Text = error ?? "";
        if (OkBtn != null) OkBtn.IsEnabled = error == null;
        return error == null;
    }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (!Validate()) return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
