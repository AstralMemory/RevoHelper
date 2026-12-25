using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace RevoHelper.App;

public partial class MainWindow
{
    private readonly SemaphoreSlim chargeLimitCommitGate = new(1, 1);
    private long chargeLimitCommitVersion;

    private async void ExperimentalChargeToggle_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not CheckBox toggle) return;
        try
        {
            var charge = ViewModel.Experiments.Charge;
            if (!IsLoaded || !charge.CanToggle) return;
            var enabled = toggle.IsChecked == true;
            await charge.SetEnabledAsync(enabled);
        }
        finally { toggle.GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget(); }
    }

    // Only a click on a limit applies one: bindings and initialization never do. With the switch off the click just
    // chooses the limit for when it is turned on.
    private void ExperimentalChargeLimit_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !int.TryParse(tag, out var index)) return;
        var charge = ViewModel.Experiments.Charge;
        if (IsLoaded && charge.CanChooseLimit)
        {
            charge.SelectedLimitIndex = index;
            var version = Interlocked.Increment(ref chargeLimitCommitVersion);
            _ = CommitExperimentalChargeLimitAsync(version);
        }
        // The marks follow the chosen limit, also when the choice was not taken.
        foreach (var choice in new[] { ChargeLimitSixty, ChargeLimitEighty, ChargeLimitHundred })
            choice.GetBindingExpression(ToggleButton.IsCheckedProperty)?.UpdateTarget();
    }

    private async Task CommitExperimentalChargeLimitAsync(long version)
    {
        await chargeLimitCommitGate.WaitAsync();
        try
        {
            if (version == Volatile.Read(ref chargeLimitCommitVersion) && IsLoaded)
                await ViewModel.Experiments.Charge.CommitSelectedLimitAsync();
        }
        finally { chargeLimitCommitGate.Release(); }
    }

    private async void ExperimentalChargeRecover_Click(object sender, RoutedEventArgs e) =>
        await ViewModel.Experiments.Charge.RecoverAsync();
}
