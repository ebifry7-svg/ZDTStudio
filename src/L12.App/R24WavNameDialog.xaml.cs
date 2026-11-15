using System.IO;
using System.Windows;
using R24.Core;

namespace L12.App;

/// <summary>
/// Asks for a replacement filename when a WAV's own name is one the R24 cannot hold (non-ASCII, an
/// unusable symbol, or over 219 characters). Prefilled with a sanitised suggestion, so OK is usually
/// all that is needed. The source file on disk is never touched — the new name only applies to the
/// copy written into the project's AUDIO folder.
/// </summary>
public partial class R24WavNameDialog : Window
{
    /// <summary>The chosen filename, extension included.</summary>
    public string FileName => NameBox.Text.Trim() + ".wav";

    public R24WavNameDialog(string sourcePath, string reason, string suggestion)
    {
        InitializeComponent();
        ReasonText.Text = $"'{Path.GetFileName(sourcePath)}' はこの名前のままでは R24 で扱えません。";
        SourceText.Text = reason;
        NameBox.Text = Path.GetFileNameWithoutExtension(suggestion);
        Loaded += (_, _) => { NameBox.Focus(); NameBox.SelectAll(); Validate(); };
    }

    private void NameBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e) => Validate();

    private bool Validate()
    {
        var error = R24Project.ValidateWavFileName(NameBox.Text.Trim() + ".wav");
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
