using System.Windows;
using System.Windows.Controls;
using InkFlow.Core.Stamps;

namespace InkFlow.App.Views;

public partial class StampNameDialog : Window
{
    private string? _validatedTitle;

    public StampNameDialog(
        string defaultName = "我的图案",
        string dialogTitle = "保存为自建图案",
        string promptText = "给这组笔迹起个图案名字（下次上课可直接一键盖章）：",
        string confirmButtonText = "保存图案")
    {
        InitializeComponent();

        Title = string.IsNullOrWhiteSpace(dialogTitle) ? "保存为自建图案" : dialogTitle;
        PromptTextBlock.Text = string.IsNullOrWhiteSpace(promptText)
            ? "给这组笔迹起个图案名字（下次上课可直接一键盖章）："
            : promptText;
        ConfirmButton.Content = string.IsNullOrWhiteSpace(confirmButtonText)
            ? "保存图案"
            : confirmButtonText;

        NameTextBox.Text = defaultName;
        Loaded += (_, _) =>
        {
            NameTextBox.Focus();
            NameTextBox.SelectAll();
        };
    }

    public string StampName => _validatedTitle ?? NameTextBox.Text.Trim();

    private void OnNameTextChanged(object sender, TextChangedEventArgs e)
    {
        if (ValidationErrorText.Visibility == Visibility.Visible)
        {
            ValidationErrorText.Text = string.Empty;
            ValidationErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (!StampFilenameCodec.ValidateTitle(NameTextBox.Text, out var normalizedTitle, out var errorMessage))
        {
            ValidationErrorText.Text = errorMessage;
            ValidationErrorText.Visibility = Visibility.Visible;
            NameTextBox.Focus();
            NameTextBox.SelectAll();
            return;
        }

        _validatedTitle = normalizedTitle;
        DialogResult = true;
    }
}
