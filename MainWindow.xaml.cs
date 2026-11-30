using System.Windows;
using System.Windows.Input;
using NetworkMonitoring.ViewModels;

namespace NetworkMonitoring;

public partial class MainWindow : Window
{
    readonly MainViewModel vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = vm;
        Loaded += (_, _) => vm.Start();
        Closing += (_, _) => vm.Stop();
    }

    void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && vm.SaveNameCommand.CanExecute(null)) vm.SaveNameCommand.Execute(null);
    }

    void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F5 && vm.ScanCommand.CanExecute(null)) vm.ScanCommand.Execute(null);
        else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); }
    }
}
