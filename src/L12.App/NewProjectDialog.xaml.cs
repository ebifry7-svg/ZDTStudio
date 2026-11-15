using System.Windows;
using L12.Core;

namespace L12.App;

public partial class NewProjectDialog : Window
{
    public string ProjectName => NameBox.Text;
    public int SampleRateHz => SrBox.SelectedIndex switch { 1 => 48000, 2 => 96000, _ => 44100 };

    public NewProjectDialog(string defaultName, bool showFormat = true, string okText = "作成")
    {
        InitializeComponent();
        OkBtn.Content = okText;
        NameBox.Text = defaultName;
        if (!showFormat)
        {
            FormatSection.Visibility = Visibility.Collapsed; // SizeToContent shrinks the window to match
        }
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); Validate(); };
    }

    private void NameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => Validate();

    private bool Validate()
    {
        var error = L12Project.ValidateFolderName(NameBox.Text);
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
