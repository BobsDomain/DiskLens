using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace DiskLens.App.ViewModels;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected void OnPropertyChanged([CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Raise PropertyChanged for every property (empty name).</summary>
    public void RefreshAll() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }
}

public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _execute;
    private readonly Func<object?, bool>? _canExecute;

    public RelayCommand(Action execute, Func<bool>? canExecute = null)
        : this(_ => execute(), canExecute == null ? null : _ => canExecute()) { }

    public RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null)
    {
        _execute = execute;
        _canExecute = canExecute;
    }

    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _canExecute?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) => _execute(parameter);
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Everything the view models need from the UI layer (keeps them testable / UI-free).</summary>
public interface IUiServices
{
    string? PickFolder(string? initial);
    string? SaveFile(string filter, string defaultName);
    string? OpenFile(string filter);
    void OpenWithShell(string path);
    void ShowInExplorer(string path);
    void ShowProperties(string path);
    void SetClipboard(string text);
    bool Confirm(string message, string title);
    void ShowError(string message);
    void ShowInfo(string message);
    bool DeleteToRecycleBin(string path, out string? error);
    void RestartElevated(string? scanPath);
    bool IsElevated { get; }
    void Post(Action action);
    IDisposable StartTimer(TimeSpan interval, Action tick);
    /// <summary>Theme the app started with (from saved settings).</summary>
    AppTheme SavedTheme { get; }
    /// <summary>Switch theme now and remember it.</summary>
    void ApplyTheme(AppTheme theme);
}
