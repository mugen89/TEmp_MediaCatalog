using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using BasicMedia.Desktop.ViewModels;

namespace BasicMedia.Desktop.Views;

/// <summary>The assign strip (see <see cref="AssignPanelVM"/>). Pages drag their selection onto a row with <see cref="StartDrag"/>.</summary>
public partial class AssignPanel : UserControl
{
    /// <summary>Drag data format: the value is the page (<see cref="IAssignHost"/>) whose selection is being dragged.</summary>
    public const string DragFormat = "BasicMedia.AssignSelection";

    private AssignPanelVM? _vm;

    public AssignPanel()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (_vm is not null) _vm.FocusSearchRequested -= OnFocusSearch;
            _vm = e.NewValue as AssignPanelVM;
            if (_vm is not null) _vm.FocusSearchRequested += OnFocusSearch;
        };
    }

    /// <summary>Drag a page's selection; drop it on a row of the strip to file it there.</summary>
    public static void StartDrag(DependencyObject source, IAssignHost host)
    {
        try { DragDrop.DoDragDrop(source, new DataObject(DragFormat, host), DragDropEffects.Copy | DragDropEffects.Move); }
        catch (Exception e) { App.Log(e); }
    }

    private void OnFocusSearch(object? sender, EventArgs e) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        });

    private void Target_Click(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject d && Behave.FindAncestor<Button>(d) is not null) return;
        if (sender is FrameworkElement { DataContext: AssignTargetVM t } && _vm is { } vm) _ = vm.Assign(t);
    }

    private void Open_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AssignTargetVM t }) _vm?.Open(t);
    }

    private void Create_Click(object sender, MouseButtonEventArgs e) => _vm?.CreateCommand.Execute(null);

    private void Hide_Click(object sender, RoutedEventArgs e) => _vm?.Hide();

    private void Sort_Click(object sender, RoutedEventArgs e)
    {
        if (_vm is not { } vm || sender is not FrameworkElement fe) return;
        Menus.Drop(fe, AssignPanelVM.SortOptions.Select(o => (object?)Menus.Check(o.Label, vm.Sort == o.Value, () => vm.Sort = o.Value)));
    }

    private void Search_KeyDown(object sender, KeyEventArgs e)
    {
        if (_vm is not { } vm) return;
        switch (e.Key)
        {
            case Key.Down:
                vm.MoveTop(1);
                e.Handled = true;
                break;
            case Key.Up:
                vm.MoveTop(-1);
                e.Handled = true;
                break;
            case Key.Enter:
                SearchBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                vm.EnterCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Escape when vm.Search.Length > 0:
                vm.Search = "";
                e.Handled = true;
                break;
        }
    }

    // ---- drag and drop from the page --------------------------------------------------------------

    private bool Accepts(DragEventArgs e) =>
        _vm is not null && e.Data.GetDataPresent(DragFormat) && ReferenceEquals(e.Data.GetData(DragFormat), _vm.Host);

    private void Target_DragOver(object sender, DragEventArgs e)
    {
        var ok = Accepts(e);
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        if (ok && sender is FrameworkElement { DataContext: AssignTargetVM t }) t.IsDropTarget = true;
        e.Handled = true;
    }

    private void Target_DragLeave(object sender, DragEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: AssignTargetVM t }) t.IsDropTarget = false;
    }

    private void Target_Drop(object sender, DragEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AssignTargetVM t }) return;
        t.IsDropTarget = false;
        if (!Accepts(e) || _vm is not { } vm) return;
        e.Handled = true;
        _ = vm.Assign(t);
    }
}
