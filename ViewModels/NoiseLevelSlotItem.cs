using System.ComponentModel;
using Avalonia.Media;

namespace LargeScreenClockRevived.ViewModels;

public class NoiseLevelSlotItem : INotifyPropertyChanged
{
    private bool _isCurrent;
    private IBrush _brush;
    private IBrush _currentBrush;
    private double _fadeOpacity = 0.35;

    public NoiseLevelSlotItem(string text, IBrush brush, IBrush currentBrush)
    {
        Text = text;
        _brush = brush;
        _currentBrush = currentBrush;
    }

    public string Text { get; }

    public IBrush Brush
    {
        get => _brush;
        private set { _brush = value; OnPropertyChanged(nameof(Brush)); OnPropertyChanged(nameof(TextBrush)); }
    }

    public IBrush CurrentBrush
    {
        get => _currentBrush;
        private set { _currentBrush = value; OnPropertyChanged(nameof(CurrentBrush)); OnPropertyChanged(nameof(TextBrush)); }
    }

    public IBrush TextBrush => IsCurrent ? CurrentBrush : Brush;

    public double FadeOpacity
    {
        get => _fadeOpacity;
        private set { _fadeOpacity = value; OnPropertyChanged(nameof(FadeOpacity)); OnPropertyChanged(nameof(TextOpacity)); }
    }

    public void SetStyle(IBrush brush, IBrush currentBrush, double fadeOpacity)
    {
        Brush = brush;
        CurrentBrush = currentBrush;
        FadeOpacity = fadeOpacity;
    }

    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            OnPropertyChanged(nameof(IsCurrent));
            OnPropertyChanged(nameof(TextBrush));
            OnPropertyChanged(nameof(TextOpacity));
            OnPropertyChanged(nameof(TextFontSize));
        }
    }

    public double TextOpacity => IsCurrent ? 1.0 : FadeOpacity;

    public double TextFontSize => IsCurrent ? 19 : 15;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string? name = null)
        => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
