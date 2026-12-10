using System.Windows;

namespace STM32CubeMX.ChinesePatcher;

public partial class GuideWindow : Window
{
    public GuideWindow() => InitializeComponent();

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
