using System.ComponentModel;
using System.Runtime.CompilerServices;
using RevoHelper.Core.Control.ProcessCores;

namespace RevoHelper.App.ProcessCores;

/// <summary>One logical processor on the page: how busy it is and, while a program is chosen, whether that may use it.</summary>
public sealed class CoreCell(int number) : INotifyPropertyChanged
{
    private bool isChosen;
    private bool isChoosing;
    private bool isLeftOut;
    private string loadText = "";
    private int tick;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Number { get; } = number;
    public string Name => $"CPU {Number}";
    public LoadTrace Trace { get; } = new();
    public string LoadText { get => loadText; private set => Set(ref loadText, value); }
    /// <summary>Counts the readings, so the graph is drawn once for each.</summary>
    public int Tick { get => tick; private set => Set(ref tick, value); }
    public bool IsChosen { get => isChosen; set => Set(ref isChosen, value); }
    /// <summary>A program is chosen, so a click decides about this processor.</summary>
    public bool IsChoosing { get => isChoosing; set => Set(ref isChoosing, value); }
    /// <summary>Others are chosen and this one is not, so it steps back.</summary>
    public bool IsLeftOut { get => isLeftOut; set => Set(ref isLeftOut, value); }

    public void Add(double load)
    {
        Trace.Add(load);
        LoadText = $"{load:0}%";
        Tick++;
    }

    public void Clear()
    {
        Trace.Clear();
        LoadText = "";
        Tick++;
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string property = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(property));
    }
}
