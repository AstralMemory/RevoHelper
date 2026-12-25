using System.Windows;
using RevoHelper.Core.Control;

namespace RevoHelper.App;

public partial class MainWindow
{
    private readonly SemaphoreSlim liquidStrategyCommitGate = new(1, 1);
    private long liquidStrategyCommitVersion;

    // Quick clicks run one after another, and one that a newer click replaced while it waited is not sent at all.
    private async void LiquidCoolingStrategy_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<LiquidCoolingFanMode>(tag, out var mode)) return;
        var version = Interlocked.Increment(ref liquidStrategyCommitVersion);
        await liquidStrategyCommitGate.WaitAsync();
        try
        {
            if (version == Volatile.Read(ref liquidStrategyCommitVersion) && IsLoaded)
                await ViewModel.SetLiquidCoolingStrategyAsync(mode, CancellationToken.None);
        }
        finally { liquidStrategyCommitGate.Release(); }
    }
}
