using System.Windows;

namespace InkFlow.App.Views;

public partial class StampNameDialog : Window
{
    public StampNameDialog(string defaultName = "我的图案")
    {
        InitializeComponent();
        NameTextBox.Text = defaultName;
        Loaded += (_, _) =>
        {
            NameTextBox.Focus();
            NameTextBox.SelectAll();
        };
    }

    public string StampName => NameTextBox.Text.Trim();

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(StampName))
        {
            MessageBox.Show(this, "请先输入一个图案名称。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        DialogResult = true;
    }
}
