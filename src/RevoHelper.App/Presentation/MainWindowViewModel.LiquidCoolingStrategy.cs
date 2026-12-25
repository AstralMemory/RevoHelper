using RevoHelper.Core.Control;

namespace RevoHelper.App.Presentation;

public sealed partial class MainWindowViewModel
{
    /// <summary>Automatic or one of the four fixed strengths, as chosen on the page. The marked choice always follows
    /// the state read back, so a refused command leaves the old one marked.</summary>
    public async Task SetLiquidCoolingStrategyAsync(LiquidCoolingFanMode mode, CancellationToken cancellationToken)
    {
        try
        {
            if (CanControlLiquidCoolingStrategy && !isShuttingDown) await SetLiquidCoolingFanAsync(mode, cancellationToken);
        }
        finally { NotifyLiquidCoolingStrategy(); }
    }

    private void NotifyLiquidCoolingStrategy()
    {
        OnPropertyChanged(nameof(IsLiquidCoolingSmartStrategy));
        OnPropertyChanged(nameof(IsLiquidCoolingQuieterStrategy));
        OnPropertyChanged(nameof(IsLiquidCoolingQuietStrategy));
        OnPropertyChanged(nameof(IsLiquidCoolingBalancedStrategy));
        OnPropertyChanged(nameof(IsLiquidCoolingMaximumStrategy));
    }
}
