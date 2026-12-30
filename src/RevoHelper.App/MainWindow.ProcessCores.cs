using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using RevoHelper.App.Presentation;
using RevoHelper.App.ProcessCores;

namespace RevoHelper.App;

// The page that keeps programs on chosen cores: its programs in the drawer, the processors in the home page's place.
public partial class MainWindow
{
    private void PerformanceCoresTab_Changed(object sender, RoutedEventArgs e) => UpdateProcessCoresPage();

    private void UpdateProcessCoresPage()
    {
        if (DataContext is not MainWindowViewModel viewModel) return;
        viewModel.ProcessCores.SetPage(
            PerformanceCoresTab.IsChecked == true && viewModel.ActiveDrawer is HomeDrawer.Performance, IsShownForSystemStatus);
    }

    private void CoreCells_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (!ViewModel.ProcessCores.HasSelection || CoreAt(e.GetPosition(CoreCells)) is not { } core) return;
        ViewModel.ProcessCores.BeginDrag(core);
        // The arrow keys go on from the cell that was clicked, as with any button.
        if (CoreCells.ItemContainerGenerator.ContainerFromItem(core) is ContentPresenter { } cell &&
            VisualTreeHelper.GetChildrenCount(cell) > 0 && VisualTreeHelper.GetChild(cell, 0) is ToggleButton button) button.Focus();
        CoreCells.CaptureMouse();
        e.Handled = true;
    }

    private void CoreCells_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (CoreCells.IsMouseCaptured && CoreAt(e.GetPosition(CoreCells)) is { } core) ViewModel.ProcessCores.DragTo(core);
    }

    private void CoreCells_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (CoreCells.IsMouseCaptured) CoreCells.ReleaseMouseCapture();
    }

    private void CoreCells_LostMouseCapture(object sender, MouseEventArgs e) => ViewModel.ProcessCores.EndDrag();

    private CoreCell? CoreAt(Point place) =>
        CoreCells.InputHitTest(place) is DependencyObject element &&
        ItemsControl.ContainerFromElement(CoreCells, element) is { } cell
            ? CoreCells.ItemContainerGenerator.ItemFromContainer(cell) as CoreCell : null;

    private void DeselectProgram_Click(object sender, RoutedEventArgs e) => ViewModel.ProcessCores.ClearSelection();
    private void ChooseAllCores_Click(object sender, RoutedEventArgs e) => ViewModel.ProcessCores.ChooseAll();
    private void ChooseNoCores_Click(object sender, RoutedEventArgs e) => ViewModel.ProcessCores.ChooseNone();
    private void InvertCores_Click(object sender, RoutedEventArgs e) => ViewModel.ProcessCores.InvertChoice();
    private void ApplyCoreAssignment_Click(object sender, RoutedEventArgs e) => ViewModel.ProcessCores.Assign();
    private void RemoveCoreAssignment_Click(object sender, RoutedEventArgs e) => ViewModel.ProcessCores.Remove();
}
