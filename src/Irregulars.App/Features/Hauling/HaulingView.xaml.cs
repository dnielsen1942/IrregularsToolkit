using System.Windows.Controls;

namespace Irregulars.App.Features.Hauling;

public partial class HaulingView : UserControl
{
    public HaulingView() => InitializeComponent();

    private void LinesGrid_CellEditEnding(object? sender, DataGridCellEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit) return;
        // Let the binding write the value first, then re-plan.
        Dispatcher.BeginInvoke(() =>
        {
            LinesGrid.CommitEdit(DataGridEditingUnit.Row, true);
            (DataContext as HaulingViewModel)?.LineEdited();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }
}
