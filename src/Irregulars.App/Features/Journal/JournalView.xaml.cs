using System.Windows.Controls;
using System.Windows.Threading;
using Irregulars.Core.Storage;

namespace Irregulars.App.Features.Journal;

public partial class JournalView : UserControl
{
    public JournalView() => InitializeComponent();

    /// <summary>Save a ledger row once its edit is committed (after the binding has written the new value).</summary>
    private void LedgerRowEditEnding(object sender, DataGridRowEditEndingEventArgs e)
    {
        if (e.EditAction != DataGridEditAction.Commit || e.Row.Item is not LedgerEntry entry) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () => (DataContext as JournalViewModel)?.SaveEntry(entry));
    }
}